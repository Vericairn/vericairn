// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vericairn.Protocol;

/// <summary>The API version every route carries.</summary>
public static class ApiVersion
{
    /// <summary>Route prefix.</summary>
    public const string Prefix = "/v1";

    /// <summary>The version string reported by the daemon.</summary>
    public const string Current = "1";
}

/// <summary>One validation or check finding.</summary>
/// <param name="Severity">info, warning or error.</param>
/// <param name="Code">Stable code.</param>
/// <param name="Location">Repository-relative location or a safe local recovery identifier; never a machine path.</param>
/// <param name="Message">Explanation.</param>
public sealed record FindingDto(string Severity, string Code, string Location, string Message);

/// <summary>Why a request was not completed, including recovery after storage: a reason and, for rejected records, the findings.</summary>
/// <param name="Code">Stable code: refused, rejected, not-found, invalid, denied (a loopback or local-network request not signed by a device admitted now and permitted there, or a pairing code that is unknown, expired, used, exhausted or does not match) or provider (a release provider's refusal, inside a release response); conflict (a stale or divergent communication revision); reconcile-required (companion publication needs recovery after storage, or unresolved local recovery journals hold record writes).</param>
/// <param name="Message">Explanation with the permitted next action.</param>
/// <param name="Findings">Findings behind a rejection; may be empty.</param>
public sealed record Problem(string Code, string Message, IReadOnlyList<FindingDto> Findings);

/// <summary>A record that was written.</summary>
/// <param name="Path">Repository-relative path.</param>
/// <param name="Id">Record id.</param>
/// <param name="Hash">Content hash.</param>
public sealed record RecordWritten(string Path, string Id, string Hash);

/// <summary>One runtime or server's evidence of observing a revocation, as of the stated time.</summary>
/// <param name="Kind">runtime or server.</param>
/// <param name="Identity">The observing instance's identifier, its paired identity fingerprint when available, or a journal epoch.</param>
/// <param name="Evidence">written, write-served, record-read, server-read, journal-written or journal-found.</param>
/// <param name="At">When the runtime or server observed it.</param>
public sealed record RevocationObserver(string Kind, string Identity, string Evidence, string At);

/// <summary>One exact revocation revision and the runtime and server observations supported by their evidence.</summary>
/// <param name="Id">Revocation record id.</param>
/// <param name="Hash">Revocation record hash.</param>
/// <param name="At">The record's claimed envelope time.</param>
/// <param name="RevokedAt">The effective time stated in the revocation, when present.</param>
/// <param name="Counts">Whether the revision counts in this copy.</param>
/// <param name="Current">Whether the revision is this copy's current admission of the device.</param>
/// <param name="Observations">Observations of this exact id and hash.</param>
public sealed record DeviceRevocationReach(string Id, string Hash, string At, string? RevokedAt, bool Counts, bool Current, IReadOnlyList<RevocationObserver> Observations);

/// <summary>Revocation observations available to the answering runtime for one device.</summary>
/// <param name="Device">The device's identity, even if the request named a later revision.</param>
/// <param name="Revocations">The device's revocation revisions in the answering runtime's copy.</param>
/// <param name="JournalProblem">Why retained journal evidence could not be read, when applicable.</param>
public sealed record DeviceRevocationReachReport(string Device, IReadOnlyList<DeviceRevocationReach> Revocations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? JournalProblem = null);

/// <summary>The outcome of a write. An interrupted companion batch carries both the stored record and its recovery problem, with HTTP 200 over the daemon. A refusal has no stored record.</summary>
/// <param name="Written">The record, when written.</param>
/// <param name="Problem">A refusal, or a recovery problem after the named record was already stored; never retry that record as new work.</param>
public sealed record WriteOutcome(RecordWritten? Written, Problem? Problem)
{
    /// <summary>True when the record and any required companion publication completed.</summary>
    [JsonIgnore]
    public bool Ok => Written is not null && Problem is null;

    /// <summary>The history checkpoint a trigger wrote in the same batch as the record, or why none could be (0.9.2); absent when no trigger applied.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TriggeredCheckpoint? Checkpoint { get; init; }

    /// <summary>
    /// From 0.9.4 (CODE-73): what the write reports beside its record, each a sentence: the overlaps of a recorded assignment with the
    /// active assignments, and the write boundary's warnings, such as a completed result that names no change; absent when there is none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Notices { get; init; }

    /// <summary>The observers of this device revocation's written record. Absent on other writes and servers that do not report it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RevocationObserver>? RevocationReach { get; init; }

    /// <summary>Follow-on run stops with settlement findings, returned alongside the recorded goal transition.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RunStopResponse>? RunStops { get; init; }

    /// <summary>A refused work retirement after a standing goal's stop was recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Problem? RetirementProblem { get; init; }

    /// <summary>A written outcome.</summary>
    public static WriteOutcome Success(RecordWritten written) => new(written, null);

    /// <summary>A failed outcome.</summary>
    public static WriteOutcome Fail(Problem problem) => new(null, problem);
}

/// <summary>The daemon's identity and what it serves.</summary>
/// <param name="Api">API version.</param>
/// <param name="Vericairn">Product version.</param>
/// <param name="Estate">Estate id.</param>
/// <param name="Root">Estate root on the daemon's machine.</param>
/// <param name="Profile">Storage profile.</param>
/// <param name="RecordFormat">Record format.</param>
/// <param name="StartedAt">When the daemon started.</param>
/// <param name="ProcessId">Process id.</param>
public sealed record HealthResponse(string Api, string Vericairn, string Estate, string Root, string Profile, long RecordFormat, string StartedAt, int ProcessId)
{
    /// <summary>The run whose MCP binding this request authenticated, where supplied.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BoundRun { get; init; }
}

/// <summary>The estate's status: human text and canonical JSON. Compact attention derives from records alone; policy and writing sections identify their complete record and repository basis.</summary>
/// <param name="Text">Rendered status.</param>
/// <param name="Json">
/// Canonical status document. From 0.9.7, run entries with waiting work at the newest record's time carry <c>waitingSteps</c>.
/// Each gives the step's <c>name</c>, <c>title</c> and <c>waitingWork</c>. The run's <c>asOf</c> and
/// <c>waitingStepsBasis</c> label this historical snapshot.
/// </param>
/// <param name="HasErrors">Whether errors exist.</param>
public sealed record StatusResponse(string Text, JsonElement Json, bool HasErrors)
{
    /// <summary>
    /// Current placed work from live runs, derived on the same runtime clock as goal next, alongside the canonical document.
    /// The object gives the read's <c>asOf</c> and a <c>steps</c> array. Each entry gives <c>goalTitle</c>, the step's
    /// <c>name</c>, <c>title</c> and its <c>waitingWork</c>. An empty array means there are no current rows.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? LiveWaitingWork { get; init; }

    /// <summary>Local requested progress beside liveness; separate from the portable record-derived Json and Text.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RequestedProgress>? RequestedProgress { get; init; }

    /// <summary>Recent exposure refusals observed locally, separate from the canonical status document.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ExposureRefusalRow>? ExposureRefusals { get; init; }

    /// <summary>The event journal's position as of this read, sealed for the reader, so a stream from it leaves no gap (0.9.2); null when the runtime keeps no journal.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EventsCursor { get; init; }
}

/// <summary>
/// The progress report: where the estate stands, its work orders by state, each published release and
/// what it contained, what comes next by release, the next eligible work and what waits on the operator. The same on every machine for
/// the same records in its record-derived sections; agentClaims adds local contributor claims and runSignals adds worker observations.
/// The attention array extends status's compact record-derived references with labelled runtime-local worker concerns.
/// </summary>
/// <param name="Text">The report as text, with agent claims and worker observations labelled separately.</param>
/// <param name="Json">The report as canonical JSON (format vericairn.progress/1).</param>
/// <param name="HasErrors">Whether the check the report shows found errors.</param>
public sealed record ProgressResponse(string Text, JsonElement Json, bool HasErrors)
{
    /// <summary>The event journal's position as of this read, sealed for the reader, so a stream from it leaves no gap (0.9.2); null when the runtime keeps no journal.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EventsCursor { get; init; }
}

/// <summary>Findings of a validation or check.</summary>
/// <param name="Summary">For example '161 records'.</param>
/// <param name="Errors">Error count.</param>
/// <param name="Warnings">Warning count.</param>
/// <param name="Findings">Sorted findings.</param>
/// <param name="Policies">The same policy snapshot displayed by status and progress, when checking.</param>
/// <param name="WritingExceptions">Entries, counts and occurrences from that snapshot, when checking.</param>
public sealed record FindingsResponse(string Summary, int Errors, int Warnings, IReadOnlyList<FindingDto> Findings,
    PolicyResponse? Policies = null, WritingExceptionsResponse? WritingExceptions = null);

/// <summary>A record as stored.</summary>
/// <param name="Path">Repository-relative path.</param>
/// <param name="Id">Id.</param>
/// <param name="Type">Type.</param>
/// <param name="Hash">Content hash.</param>
/// <param name="Current">Whether no later record supersedes it.</param>
/// <param name="Envelope">The whole record.</param>
public sealed record RecordResponse(string Path, string Id, string Type, string Hash, bool Current, JsonElement Envelope)
{
    /// <summary>Derived status on format-3 release operations in the record list. The original envelope is unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReleaseDestinationStatus? ReleaseDestination { get; init; }
}

/// <summary>Release evidence and edition authority for the product, provider and destination of one operation.</summary>
/// <param name="Destination">The operation's original provider destination, when the binding can be resolved.</param>
/// <param name="ReleaseId">The current release record for this operation, when its evidence matches.</param>
/// <param name="ReleaseStatus">The matched release record's status.</param>
/// <param name="ProviderObservation">The last recorded observation under this operation's identity.</param>
/// <param name="EditionStatus">The decision-backed edition status, if any.</param>
/// <param name="ActiveVersion">The version selected by the operator, if any.</param>
public sealed record ReleaseDestinationStatus(string? Destination, string? ReleaseId, string? ReleaseStatus, string? ProviderObservation,
    string? EditionStatus, string? ActiveVersion);

/// <summary>A request to author a record; the runtime signs it with the author's admitted device on its machine.</summary>
/// <param name="Type">Record type.</param>
/// <param name="By">Authoring principal.</param>
/// <param name="Body">Body object.</param>
/// <param name="Subject">Subject as type:id or type:id:hash.</param>
/// <param name="Supersedes">Predecessor id.</param>
/// <param name="At">Authoring time.</param>
/// <param name="Id">Explicit id (root operator only).</param>
/// <param name="Expected">Required for policy and placement authoring: the current predecessor or policy hash, or canonical body hash for a creation.</param>
public sealed record NewRecordRequest(string Type, string By, JsonElement Body, string? Subject = null, string? Supersedes = null, string? At = null, string? Id = null, string? Expected = null)
{
    /// <summary>
    /// Binds a prepared record to the intended signing device. When omitted, the requesting device is checked first and a person's
    /// admitted verified alternate can sign an unbound plan when presence is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SigningDevice { get; init; }

    /// <summary>Requests ordinal names for new goal instances when the caller is running inside an agent run.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromRun { get; init; }
}

/// <summary>A brief: everything a contributor needs, from the records alone.</summary>
/// <param name="Markdown">Human form.</param>
/// <param name="Json">Machine form.</param>
/// <param name="MarkdownMeasurement">Exact measurement and identity of the complete Markdown, when supplied by a context-aware runtime.</param>
/// <param name="Problem">A context refusal; null on a complete brief.</param>
/// <param name="JsonMeasurement">Identity and measurement of the complete canonical machine brief, including its context package and accounting.</param>
public sealed record BriefResponse(string Markdown, JsonElement Json, ContextTextMeasurement? MarkdownMeasurement = null, Problem? Problem = null, ContextTextMeasurement? JsonMeasurement = null);

/// <summary>What an observer sees of a work order.</summary>
/// <param name="Text">Human form.</param>
/// <param name="Json">Machine form (the brief document, which carries attempts and results).</param>
public sealed record ObserveResponse(string Text, JsonElement Json);

/// <summary>Delegate a work order to a contributor.</summary>
/// <param name="WorkOrder">Key or id.</param>
/// <param name="Contributor">Contributor principal.</param>
/// <param name="By">Assigning principal.</param>
/// <param name="Brief">The brief object.</param>
/// <param name="Note">Free text.</param>
public sealed record AssignRequest(string WorkOrder, string Contributor, string By, JsonElement Brief, string? Note = null)
{
    /// <summary>An optional exact saved prompt, recorded as a comment with this new assignment.</summary>
    public PromptSelection? Prompt { get; init; }

    /// <summary>
    /// From 0.9.4 (CODE-73): the repository the work changes, when the brief names none: a repository resource's id or estate. A brief
    /// with a path pattern names its repository; without one, the estate's own repository fills it when the estate names no other.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Repository { get; init; }
}

/// <summary>Record the start of an attempt.</summary>
/// <param name="Assignment">Assignment id.</param>
/// <param name="By">The contributor.</param>
/// <param name="Workspace">Where the work happens.</param>
/// <param name="Note">Intent.</param>
/// <param name="At">Start time.</param>
public sealed record AttemptRequest(string Assignment, string By, string Workspace, string Note, string? At = null);

/// <summary>A contributor's latest progress claim; only a completed phase is a record.</summary>
/// <param name="Attempt">The contributor's attempt.</param>
/// <param name="By">The contributing principal.</param>
/// <param name="Phase">A stable lower-case phase name.</param>
/// <param name="Note">The progress claim.</param>
/// <param name="Completed">Whether to record the phase's completion, at most once.</param>
public sealed record WorkProgressRequest(string Attempt, string By, string Phase, string Note, bool Completed = false)
{
    /// <summary>Optional format-3 typed value: accurate (done, optional total, unit, optional estimatePercent), best-effort (percent), or not-measurable. Raw members are retained for strict runtime validation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Progress { get; init; }

    /// <summary>Optional short status sentence; required when the effective progress request says so.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StatusText { get; init; }
}

/// <summary>A progress claim, explicitly separate from the worker's observations.</summary>
/// <param name="Attempt">The attempt.</param>
/// <param name="By">The contributor.</param>
/// <param name="Phase">The named phase.</param>
/// <param name="Note">What the contributor claims.</param>
/// <param name="At">When it was submitted.</param>
/// <param name="Completed">Whether the phase was claimed complete.</param>
/// <param name="Record">The completion record, if any.</param>
public sealed record WorkProgressClaim(string Attempt, string By, string Phase, string Note, string At, bool Completed, string? Record = null)
{
    /// <summary>The retained typed value, when given; percent and estimatePercent always mean estimates.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Progress { get; init; }

    /// <summary>The contributor's status sentence, when given.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StatusText { get; init; }
}

/// <summary>A progress submission; a successful interim note has no written record.</summary>
/// <param name="Claim">The claim now shown.</param>
/// <param name="Written">The single phase completion record, if requested.</param>
/// <param name="Problem">Why nothing was submitted, if refused.</param>
public sealed record WorkProgressResponse(WorkProgressClaim? Claim, RecordWritten? Written = null, Problem? Problem = null)
{
    /// <summary>Whether the claim was submitted.</summary>
    public bool Ok => Claim is not null && Problem is null;
}

/// <summary>Submit the result of an attempt.</summary>
/// <param name="Attempt">Attempt id.</param>
/// <param name="By">The contributor.</param>
/// <param name="Body">Result body, including exact duty bindings when supplied.</param>
/// <param name="Expected">Expected current attempt hash; required for a duty result.</param>
public sealed record ResultRequest(string Attempt, string By, JsonElement Body, string? Expected = null);

/// <summary>Request an amendment of an assignment.</summary>
/// <param name="Assignment">Assignment id.</param>
/// <param name="By">Requesting principal.</param>
/// <param name="Body">Amendment body.</param>
public sealed record AmendRequest(string Assignment, string By, JsonElement Body);

/// <summary>One device as the estate and this machine see it.</summary>
/// <param name="Id">Device id.</param>
/// <param name="Principal">Principal id.</param>
/// <param name="PrincipalName">Principal name.</param>
/// <param name="Name">Device name.</param>
/// <param name="Platform">Platform.</param>
/// <param name="Custody">Custody kind.</param>
/// <param name="Admission">admitted, revoked or not admitted.</param>
/// <param name="HeldHere">Whether this machine holds its key.</param>
/// <param name="Presence">required, declared or none: whether each signature needs the owner's presence, or a paired key only claimed it (record format 2).</param>
/// <param name="Purpose">signing or recovery (record format 2).</param>
/// <param name="Profiles">The connectivity profiles the device is permitted, from 0.6.0.</param>
public sealed record DeviceRow(string Id, string Principal, string? PrincipalName, string? Name, string? Platform, string? Custody, string Admission, bool HeldHere, string? Presence = null, string? Purpose = null, IReadOnlyList<string>? Profiles = null)
{
    /// <summary>True when this Android presence device was enrolled with the allowlisted development signer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DevelopmentBuild { get; init; }
}

/// <summary>Create a device for a principal on the runtime's machine.</summary>
/// <param name="Principal">Principal id.</param>
/// <param name="Name">Device name.</param>
/// <param name="Custody">Custody: default (the strongest this machine offers), file, cng on Windows, secure-enclave on a Mac, or secret-service on Linux.</param>
/// <param name="Profiles">Permitted profiles.</param>
/// <param name="Presence">Whether every signature needs the owner's presence, where the custody enforces it; when omitted, a person's device needs it wherever its custody enforces it and an agent's or a service's never does.</param>
public sealed record DeviceCreateRequest(string Principal, string Name, string? Custody = null, IReadOnlyList<string>? Profiles = null, bool? Presence = null)
{
    /// <summary>Use run for an agent device restricted to bound worker MCP servers.</summary>
    public string? Purpose { get; init; }
}

/// <summary>Admit a device.</summary>
/// <param name="Device">Device id.</param>
/// <param name="By">Admitting principal.</param>
/// <param name="Note">Why.</param>
/// <param name="Recovery">Absolute path of the operator's recovery key, to sign with it when no admitted device of the operator is left; from record format 2.</param>
/// <param name="Passphrase">The recovery key's passphrase.</param>
public sealed record AdmitRequest(string Device, string By, string Note, string? Recovery = null, string? Passphrase = null);

/// <summary>Make the operator's recovery device: a key made in memory, written once encrypted to a file for offline keeping, never held by this machine; from record format 2.</summary>
/// <param name="Principal">The operator the device acts for.</param>
/// <param name="Name">Descriptive name, never a machine path.</param>
/// <param name="Output">Absolute path of the new key file; an existing file is never overwritten.</param>
/// <param name="Passphrase">The passphrase that encrypts the key, of at least twelve characters.</param>
public sealed record DeviceRecoveryRequest(string Principal, string Name, string Output, string Passphrase);

/// <summary>Rename a device, keeping its identity; from record format 2.</summary>
/// <param name="Device">Device id: its identity or any revision.</param>
/// <param name="Name">The new descriptive name.</param>
public sealed record DeviceRenameRequest(string Device, string Name);

/// <summary>Give a device a new key, keeping its identity, signed by the previous key and the new one; from record format 2.</summary>
/// <param name="Device">Device id: its identity or any revision.</param>
/// <param name="Custody">Custody of the new key: file, cng, or secure-enclave on a Mac; the current custody when omitted.</param>
/// <param name="Presence">Whether every signature with the new key needs the owner's presence, Secure Enclave custody only; when omitted, the device keeps its presence where the new custody enforces it.</param>
public sealed record DeviceRotateRequest(string Device, string? Custody = null, bool? Presence = null);

/// <summary>A declared living document and its derived state.</summary>
/// <param name="Path">The document's repository-relative path.</param>
/// <param name="Repository">The resource record of the repository that holds it; null for the estate's own repository.</param>
/// <param name="Declaration">The current declaration's id.</param>
/// <param name="Title">The document's title.</param>
/// <param name="State">current, due or unavailable.</param>
/// <param name="Level">The level it is due at: remind, warn or refuse; null when it is current.</param>
/// <param name="Reasons">Every trigger newer than its latest clearance.</param>
/// <param name="Clearance">The latest clearance's record id, or null.</param>
/// <param name="Unavailable">The pack contributions it names that no installed pack provides.</param>
/// <param name="Notes">What could not be evaluated here, and why.</param>
public sealed record DocumentRow(string Path, string? Repository, string Declaration, string? Title, string State, string? Level, IReadOnlyList<DocumentReason> Reasons, string? Clearance, IReadOnlyList<string> Unavailable, IReadOnlyList<string> Notes);

/// <summary>Why a living document is due.</summary>
/// <param name="On">The trigger.</param>
/// <param name="Level">remind, warn or refuse.</param>
/// <param name="Summary">What fired it.</param>
/// <param name="Record">The record that fired it; null for covered paths.</param>
public sealed record DocumentReason(string On, string Level, string Summary, string? Record);

/// <summary>Review a living document: the runtime reads its content, records the covered paths' identity and the triggers it answers, and runs its declared checks.</summary>
/// <param name="By">The reviewing principal.</param>
/// <param name="Outcome">current, revised or needs-change.</param>
/// <param name="Summary">What was checked.</param>
/// <param name="Findings">What was found: severity (error, warning or info), summary and optional location.</param>
/// <param name="Commit">For a document of another repository, the commit reviewed.</param>
/// <param name="Independence">For a document of another repository, whose author the estate's records do not show, the reviewer's independence of its content: self, independent-agent or operator; without it, self for a principal that holds the builder role, else judged from the estate's records. An estate file's revisions decide its reviewer's independence, and a statement that differs is refused. From 0.6.0.</param>
public sealed record DocumentReviewRequest(string By, string Outcome, string Summary, IReadOnlyList<DocumentFinding>? Findings = null, string? Commit = null, string? Independence = null)
{
    /// <summary>Optional individual section reviews. Required for a template instance; the existing constructor is unchanged.</summary>
    public IReadOnlyList<DocumentSectionReview>? Sections { get; init; }
}

/// <summary>Pin the exact bytes of an authored document in the estate repository as its next revision.</summary>
/// <param name="Path">Normalized repository-relative file path under design/ or docs/.</param>
/// <param name="By">The authoring principal.</param>
/// <param name="Summary">What this revision is or changes.</param>
/// <param name="Title">The title; otherwise the current pin's title or the first pin's file name without its extension.</param>
/// <param name="Expected">Expected current pin record id; a mismatch refuses without writing.</param>
public sealed record DocumentPinRequest(string Path, string By, string Summary, string? Title = null, string? Expected = null)
{
    /// <summary>Refresh existing template regions or a converted revision history, including with unchanged authored bytes, in one recoverable batch.</summary>
    public bool RenderTemplate { get; init; }

    /// <summary>Convert the hand-written opening history to a generated region; every existing line must have a record.</summary>
    public bool ConvertRevisions { get; init; }

    /// <summary>The exact decision carried by the new revision, when one applies.</summary>
    public string? Decision { get; init; }
}

/// <summary>The exact document pin receipt and its revision, or a refusal. A stored receipt with a problem requires reconciliation.</summary>
/// <param name="Written">The recorded revision's receipt, when stored.</param>
/// <param name="Revision">The recorded document revision number, when stored.</param>
/// <param name="Problem">Why the pin was refused, or why its stored companions need reconciliation.</param>
public sealed record DocumentPinResponse(RecordWritten? Written, long? Revision, Problem? Problem)
{
    /// <summary>Whether the pin was recorded without a problem.</summary>
    public bool Ok => Written is not null && Problem is null;
}

/// <summary>A finding of a document review.</summary>
/// <param name="Severity">error, warning or info.</param>
/// <param name="Summary">What was found.</param>
/// <param name="Location">Where, optionally.</param>
public sealed record DocumentFinding(string Severity, string Summary, string? Location = null);

/// <summary>One goal: its current revision, title and status, and its sponsor.</summary>
/// <param name="Id">The current revision's record id.</param>
/// <param name="Hash">The current revision's hash.</param>
/// <param name="Title">The title.</param>
/// <param name="Status">proposed, active, paused, budget-limited, blocked, impossible, abandoned or achieved.</param>
/// <param name="Sponsor">The sponsor's principal id.</param>
/// <param name="SponsorName">The sponsor's name.</param>
public sealed record GoalRow(string Id, string Hash, string Title, string Status, string Sponsor, string? SponsorName);

/// <summary>
/// A goal as <c>vericairn goal</c> shows it: its objective, sponsor, status and granted budget, each condition's verdict (met, not-met
/// or unknown) with the records it read beside its current evaluation's verdict, its steps, and what stands between it and its
/// acceptance. The same on every machine for the same records.
/// </summary>
/// <param name="Text">Human form.</param>
/// <param name="Json">Machine form, canonical.</param>
public sealed record GoalResponse(string Text, JsonElement Json)
{
    /// <summary>The event journal's position as of this read, sealed for the reader, so a stream from it leaves no gap (0.9.2); null when the runtime keeps no journal.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EventsCursor { get; init; }

    /// <summary>The exact status record for an active goal, if the runtime supports a pinned transition.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActiveStatusHash { get; init; }
}

/// <summary>
/// A goal's next steps routed from the runtime's machine (the next-eligible view with routing and budget): each of its steps with the
/// state status derives, what holds each planned one, and for each eligible one the principal its role's roster reaches, or why none
/// is available, with whether the goal's budget allows it; the goal's ledger and its asks. It reads that machine's launchers and keys,
/// so it is not the same on every machine; reading it records and starts nothing.
/// </summary>
/// <param name="Text">Human form.</param>
/// <param name="Json">
/// Canonical <c>vericairn.next/1</c> document. From 0.9.7, <c>waitingWork</c> lists the placed work orders that contribute
/// to a step's unmet done predicates, once per step instance. Each entry gives <c>key</c>, <c>title</c>, the <c>state</c> as
/// evaluated by the predicate, an <c>action</c> that can clear the contribution, and nullable <c>waitsOn</c> and
/// <c>waitsOnName</c> for the next actor authorized at the live read time. Both actor fields are null when a
/// signed-history closing refuses the root operator's proposed acceptance. Entries are ordered by work order key.
/// Current acceptances count toward verdicts and stay out of the list. Retired orders can appear for a state maximum
/// or when they can enter the needed state for a minimum. Only a live run's unsettled steps can have rows.
/// An unmet predicate can have an empty list. Older runtimes may omit the action or list, and steps outside a flow may omit the list.
/// </param>
public sealed record NextResponse(string Text, JsonElement Json);

/// <summary>
/// From 0.9.4, a standing agent's state, triggers and next due times, period caps and spend, concurrency and failure pause, and each
/// occurrence with its key and state (due, deferred with its reason, running, assigned, settled, disposed or held). The asOf parameter
/// sets the UTC time for occurrence evaluation and defaults to the runtime's current time. From 0.9.7, a proposed standing agent also
/// shows its declared needs. Grant availability uses the runtime's current time and local routing. Reading writes no estate records.
/// </summary>
/// <param name="Text">Human form.</param>
/// <param name="Json">Machine form, canonical: format vericairn.due/1.</param>
public sealed record GoalDueResponse(string Text, JsonElement Json);

/// <summary>
/// From 0.9.4 (CODE-73; the estate's design/measured-work.md § 5): the overlap check's view. The active assignments by repository, each
/// with its effective permitted paths (its interpretable patterns less its exclusions, and in the estate's own repository less records/
/// and objects/) and why it is active, and every overlap of two of them with its patterns, its witnesses (up to 20 tracked paths at the
/// registered clone's main line, else the shortest valid path either could create), its resolution and the concurrent-paths policies whose
/// selection it meets. Reading it records nothing; the clone's answers are this machine's, labeled so.
/// </summary>
/// <param name="Text">The view in words.</param>
/// <param name="Json">The view as JSON of format vericairn.overlaps/1.</param>
public sealed record OverlapResponse(string Text, JsonElement Json);

/// <summary>
/// From 0.9.4 (CODE-73): preview a draft brief's overlaps with the active assignments before it is recorded. Reading it records nothing.
/// </summary>
/// <param name="Brief">The draft brief, as work assign takes it.</param>
/// <param name="Repository">The repository it would change, a repository resource's id or estate, when the brief names none.</param>
public sealed record OverlapPreviewRequest(JsonElement Brief, string? Repository = null);

/// <summary>
/// Take a goal's next step, one at a time (the smallest form of Community's conductor): the first eligible step whose route acts, routed
/// from the runtime's machine. An agent's step is assigned to the agent when no assignment holds it and its run starts through the
/// worker, within the custody precondition; a person's step is assigned to the person and asked of them; a step no principal is
/// available for is asked of the sponsor. Nothing else is dispatched, and nothing is accepted. Refused over the local network,
/// since the worker runs on this machine. A device-signed request acts only for its device's principal.
/// </summary>
/// <param name="By">The principal recording the assignment, the ask and the run: an operator, the person sponsoring the goal, or a principal with local-engineering. A device-signed request names its device's principal.</param>
/// <param name="Repository">For an agent's step, the repository resource whose registered clone its workspace is made from.</param>
/// <param name="Settings">For an agent's step, the settings of the launcher routing chose, for example command.</param>
/// <param name="WallMinutes">For an agent's step, the run's cap in wall minutes; what remains of the goal's budget when omitted, and never more.</param>
/// <param name="Branch">For an agent's step, the work branch; work/ and the work order's key when omitted.</param>
/// <param name="Base">For an agent's step, what a new work branch starts from.</param>
/// <param name="Configuration">Named local launcher configuration.</param>
/// <param name="Execution">Explicit run choices.</param>
/// <param name="Allocation">Input and output token reservations, and optional maxBytes for the context payload, measured separately.</param>
/// <param name="ContextPackage">Optional expected hash of the assembled run context; a mismatch refuses dispatch.</param>
public sealed record GoalStepRequest(string By, string? Repository = null, IReadOnlyDictionary<string, string>? Settings = null, long? WallMinutes = null, string? Branch = null, string? Base = null, string? Configuration = null, JsonElement? Execution = null, JsonElement? Allocation = null, string? ContextPackage = null)
{
    /// <summary>Inspect the next step's route, brief and exposure without signing, recording, or starting work.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Check { get; init; }

    /// <summary>Optional basis from a prior check. A changed dependency refuses the step before any effect.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GoalStepBasis? Basis { get; init; }

    /// <summary>For an agent's step, up to five search queries whose top three new candidates each join the run's package as optional sources.</summary>
    public IReadOnlyList<string>? Search { get; init; }

    /// <summary>
    /// From 0.9.4, for a standing agent: the occurrence to carry, by its key as goal due lists it, or request for an occurrence of its
    /// request trigger made now; the oldest due occurrence when omitted.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Occurrence { get; init; }

    /// <summary>
    /// From 0.9.4, for a standing agent: the explicit UTC time its triggers are evaluated at, never later than the runtime's clock; the
    /// runtime's clock when omitted.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Now { get; init; }
}

/// <summary>The exact dependencies of a read-only goal step check.</summary>
/// <param name="Roster">The roster revision hash, or the goal revision hash when the goal supplies the roster.</param>
/// <param name="Grants">Applicable grants, keyed by record identity, with their revision hashes.</param>
/// <param name="SourceRevisions">The step's input and routing dependencies, keyed by identity, with their hashes.</param>
/// <param name="TargetHead">The resolved target commit; absent if the check could not establish a workspace head or the route requires no workspace.</param>
/// <param name="Configuration">Hash of the effective configuration and requested choices; absent if the route requires no configuration.</param>
public sealed record GoalStepBasis(string? Roster, IReadOnlyDictionary<string, string> Grants, IReadOnlyDictionary<string, string> SourceRevisions,
    string? TargetHead, string? Configuration);

/// <summary>What taking a goal's next step did: what was recorded and started, never more. A problem means nothing was dispatched.</summary>
/// <param name="Goal">The goal's current revision.</param>
/// <param name="Outcome">run (an agent's run started), ask (an ask recorded, with an assignment for a person), request (an operator request recorded for a run's reserved act, from 0.9.2), session (from 0.9.4, an assignment given to an agent's live session), or none (nothing to dispatch).</param>
/// <param name="Message">What happened and what follows, in words.</param>
/// <param name="Ok">Whether the step was taken as routed, or there was nothing to take.</param>
/// <param name="Step">The step taken: its work order's key.</param>
/// <param name="Route">Its route: agent, person, reserved, unavailable, attention or request.</param>
/// <param name="Principal">The principal it reached: the agent, or the person asked.</param>
/// <param name="Assignment">The assignment written to the chosen principal, when this call wrote one.</param>
/// <param name="Ask">The ask written, when this call wrote one.</param>
/// <param name="Run">For an agent, what starting its run did.</param>
/// <param name="Problem">Why nothing was dispatched.</param>
public sealed record GoalStepResponse(string Goal, string Outcome, string Message, bool Ok, string? Step = null, string? Route = null, string? Principal = null, RecordWritten? Assignment = null, RecordWritten? Ask = null, RunResponse? Run = null, Problem? Problem = null)
{
    /// <summary>The flow assignment's permitted path patterns when the step is checked without recording it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PermittedChanges { get; init; }

    /// <summary>The checked route's role, principal, launcher and session, as applicable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Routing { get; init; }

    /// <summary>The draft assignment brief, or the held brief the route would use, on a check.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Brief { get; init; }

    /// <summary>The derived exposure facts, hand-offs, labels and verdict on a check.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Exposure { get; init; }

    /// <summary>The dependencies of the check, or the fresh basis when a prior check's dependencies changed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GoalStepBasis? Basis { get; init; }

    /// <summary>The name of each dependency whose current value differs from the supplied check basis.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ChangedDependencies { get; init; }

    /// <summary>For a run's reserved act, the operator request this call wrote, carrying the step's exact command; it grants nothing (0.9.2).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecordWritten? Request { get; init; }

    /// <summary>From 0.9.4, for a decision step its rule decides, the flow-decision observation this call wrote, recording the rule's decision, or a missed deadline's default, as the run derived it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecordWritten? Decision { get; init; }

    /// <summary>
    /// From 0.9.4 (CODE-73): the overlaps the step's assignment has with the active assignments, each a sentence, and for an overlap a
    /// refuse-level concurrent-paths policy holds, that the step was recorded to run after the earlier assignment; absent when there is none.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Notices { get; init; }
}

/// <summary>
/// Take over a step an agent holds: the hand-over is a new assignment of the step, carrying the agent's brief and naming its assignment.
/// From 0.9.4 (GOAL-11) a person may hand the step to any principal the roster names for its role, citing the lapse ask.
/// </summary>
/// <param name="Assignment">The agent's assignment, which holds the step.</param>
/// <param name="By">The person recording the hand-over: the one taking over, the goal's sponsor or an operator; never an agent. A device-signed request names its device's principal.</param>
/// <param name="Contributor">Who takes the step over: the recording principal when omitted; from 0.9.4 any principal the roster names for the step's role.</param>
/// <param name="Note">Why; a sentence naming the hand-over when omitted.</param>
public sealed record TakeoverRequest(string Assignment, string By, string? Contributor = null, string? Note = null)
{
    /// <summary>
    /// From 0.9.4 (GOAL-11): the lapse ask the hand-over answers, an ask about the agent's assignment, recorded in the hand-over as its
    /// basis. Required when the step goes to anyone but a person; a person taking a step over needs none.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Basis { get; init; }
}

/// <summary>What a hand-over did: the assignment written, and the stop asked of every run of the agent's assignment still in flight.</summary>
/// <param name="Message">What happened, in words.</param>
/// <param name="Ok">Whether the hand-over was recorded.</param>
/// <param name="Assignment">The person's assignment, the hand-over record.</param>
/// <param name="Stops">The stops asked of the agent's runs in flight, each with what was observed.</param>
/// <param name="Problem">Why nothing was recorded.</param>
public sealed record TakeoverResponse(string Message, bool Ok, RecordWritten? Assignment = null, IReadOnlyList<RunStopResponse>? Stops = null, Problem? Problem = null);

/// <summary>
/// What waits on a principal, or on every principal: the asks still open or notified, oldest first, at most three delivered to each
/// principal with the recommendation first and the consequence of leaving it unanswered, and the rest waiting in order behind them.
/// The same on every machine for the same records; reading it answers nothing.
/// </summary>
/// <param name="Text">Human form.</param>
/// <param name="Json">Machine form, canonical: format vericairn.asks/1.</param>
public sealed record AsksResponse(string Text, JsonElement Json)
{
    /// <summary>The event journal's position as of this read, sealed for the reader, so a stream from it leaves no gap (0.9.2); null when the runtime keeps no journal.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EventsCursor { get; init; }
}

/// <summary>
/// Propose a goal, or a revision of one; a proposal authorizes and funds nothing, and a revision starts again from its sponsor's
/// activation. Anyone may propose a new goal; a revision of an existing one is recorded only by its sponsor when the sponsor is a
/// person, and by an operator when an agent sponsors it (decision 01M50A8KHJT1MSSS84KZKHKRHB).
/// </summary>
/// <param name="By">The proposing principal; for a revision, who decides for the goal it supersedes.</param>
/// <param name="Body">The goal record's body: title, objective, completion, constraints, kind, sponsor, budget, plan and inputs, and optionally roster, roles and limits. limits.deadline is validated and recorded but not yet enforced; goal next and goal step hold a run of a flow at limits.consecutiveFailures, which is otherwise validated and recorded but not enforced, and a direct worker run is not held by it.</param>
/// <param name="Supersedes">The goal this proposal revises, by the id of its current revision.</param>
public sealed record GoalProposeRequest(string By, JsonElement Body, string? Supersedes = null)
{
    /// <summary>Requests ordinal names for new instances when the caller is running inside an agent run.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromRun { get; init; }
}

/// <summary>An unsigned proposal and the optional workspace choices for its exposure check.</summary>
public sealed record GoalProposeCheckRequest(string By, JsonElement Body, string? Supersedes = null, bool FromRun = false,
    string? Repository = null, string? Branch = null, string? Base = null, string? Configuration = null);

/// <summary>Exposure of the proposal's inputs, each reachable step and a standing proposal's needs. The steps have no dispatch basis.</summary>
public sealed record GoalProposeCheckResponse(string Message, bool Ok, JsonElement? Exposure = null,
    IReadOnlyList<GoalStepResponse>? Steps = null, Problem? Problem = null)
{
    /// <summary>A standing proposal's needs in their declared order, even when no occurrence is due.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StandingProposalNeed>? Needs { get; init; }
}

/// <summary>Activate, pause, resume or stop a goal.</summary>
/// <param name="By">The principal acting: the goal's sponsor, or an operator for a goal an agent sponsors.</param>
/// <param name="Note">Why, and what remains; a sentence naming the action when omitted.</param>
public sealed record GoalActionRequest(string By, string? Note = null)
{
    /// <summary>
    /// From 0.9.4, with a pause: also ask every run of the goal in flight to stop. A standing agent's stop always asks them, and retires its
    /// work order.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool StopRuns { get; init; }

    /// <summary>For a reviewed pause, require this active status on the exact goal revision before writing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedActiveStatusHash { get; init; }
}

/// <summary>Evaluate a goal: the runtime gives each record predicate its verdict, and the evaluator each evidence statement.</summary>
/// <param name="By">The evaluating principal, who authored none of the goal's steps.</param>
/// <param name="Summary">What was reviewed and how.</param>
/// <param name="Verdicts">The evaluator's verdicts: one for each evidence statement, and impossible for a record predicate the runtime does not find met, where the evaluator judges so.</param>
public sealed record GoalEvaluateRequest(string By, string Summary, IReadOnlyList<GoalVerdict>? Verdicts = null);

/// <summary>An evaluator's verdict on one completion condition.</summary>
/// <param name="Condition">The condition's position in the goal, from 1.</param>
/// <param name="Verdict">met, not-yet or impossible.</param>
/// <param name="Reason">Why.</param>
/// <param name="Read">The ids of the records the evaluator read; an evidence statement found met names at least one.</param>
public sealed record GoalVerdict(int Condition, string Verdict, string Reason, IReadOnlyList<string>? Read = null);

/// <summary>Accept a goal at its current revision, relying on its current evaluation.</summary>
/// <param name="By">The accepting principal: the sponsor when the sponsor is a person, or the principal it delegated an ordinary goal's acceptance to; an operator when an agent sponsors it.</param>
/// <param name="Statement">What is accepted and on what basis.</param>
public sealed record GoalAcceptRequest(string By, string Statement)
{
    /// <summary>From 0.9.4: with a reason, the acceptance also closes the goal's run, as <see cref="GoalCloseRequest"/> does, with this reason for each unsettled step <see cref="StepReasons"/> gives none.</summary>
    public string? Reason { get; init; }

    /// <summary>From 0.9.4: the reasons for single unsettled steps, which close the goal's run with the acceptance.</summary>
    public IReadOnlyList<GoalStepReason>? StepReasons { get; init; }
}

/// <summary>
/// Close a goal's run that will not complete (from 0.9.4): each step it has not settled, neither done nor off, is recorded with its
/// reason in a goal-status of closed, and none of them counts as done. Closing is who decides for the goal's, a person: its sponsor, or
/// an operator for a goal an agent sponsors; it is neither acceptance nor stopping, and the goal may still be accepted.
/// </summary>
/// <param name="By">The closing principal: a person who decides for the goal.</param>
/// <param name="Reason">The reason for every unsettled step <paramref name="StepReasons"/> gives none.</param>
/// <param name="StepReasons">The reasons for single unsettled steps.</param>
public sealed record GoalCloseRequest(string By, string? Reason = null, IReadOnlyList<GoalStepReason>? StepReasons = null);

/// <summary>
/// Decide a run's decision step (from 0.9.4, PROC-19; the estate's design/flow.md § 5): the principal holding the step's assignment, the
/// person or the agent its role reached, records the path or paths its transition takes, the reasons and the evidence by hash, as the
/// result of that assignment, signed by its own device. Choosing a path performs nothing reserved: it only makes the steps the path leads to
/// eligible, which goal step then takes. A decision the flow requires of a person, or one never delegated, is a person's.
/// </summary>
/// <param name="By">The deciding principal: the contributor of the step's current assignment.</param>
/// <param name="Step">The step instance: its key, or key[instance] for a step that runs over a list.</param>
/// <param name="Paths">The path or paths taken; several only where the flow allows.</param>
/// <param name="Reasons">Why this path.</param>
/// <param name="Evidence">The records it rests on, each as id or type:id, pinned at their current hash.</param>
public sealed record GoalDecideRequest(string By, string Step, IReadOnlyList<string> Paths, string Reasons, IReadOnlyList<string>? Evidence = null);

/// <summary>A reason for one unsettled step of a run.</summary>
/// <param name="Step">The step instance: its key, or key[instance] for a step that runs over a list.</param>
/// <param name="Reason">Why it is left unsettled.</param>
public sealed record GoalStepReason(string Step, string Reason);

/// <summary>Revoke a device's admission.</summary>
/// <param name="Device">Device id.</param>
/// <param name="By">Revoking principal.</param>
/// <param name="Reason">Why.</param>
/// <param name="Recovery">Absolute path of the operator's recovery key, to sign with it when no admitted device of the operator is left; from record format 2.</param>
/// <param name="Passphrase">The recovery key's passphrase.</param>
public sealed record RevokeRequest(string Device, string By, string Reason, string? Recovery = null, string? Passphrase = null);

/// <summary>One release record.</summary>
/// <param name="Version">Version.</param>
/// <param name="Status">Status.</param>
/// <param name="Commit">Commit.</param>
/// <param name="Id">Record id.</param>
/// <param name="Hash">Record hash.</param>
/// <param name="Signing">Signing state.</param>
public sealed record ReleaseRow(string? Version, string? Status, string? Commit, string Id, string Hash, string? Signing);

/// <summary>
/// Submit a release as intent before effect: the operation record is written, then the build is dispatched through the provider;
/// nothing is published. The provider is the one the request names, else the one the product record declares; a request with
/// neither is refused, and a provider with no implementation on the runtime's machine is refused, never replaced by another.
/// </summary>
/// <param name="Product">Product record id the release belongs to.</param>
/// <param name="Version">The version to release, for example 0.4.0.</param>
/// <param name="Repository">The destination for the GitHub provider (owner/name); the same as the setting repository. Optional when the product declares it.</param>
/// <param name="By">Principal id recording the operation.</param>
/// <param name="Ref">The setting ref (branch or tag to build from); the provider's default when absent.</param>
/// <param name="Workflow">The setting workflow (the workflow file); the provider's default when absent.</param>
/// <param name="Reconciliation">How an earlier failed, canceled or uncertain attempt under the same identity was settled; required for a retry.</param>
/// <param name="Provider">The provider id, for example github-releases; the product's declared provider when absent.</param>
/// <param name="Settings">The provider's settings by name; they override the product's declared settings and the provider's defaults.</param>
/// <param name="Commit">Prepared exact commit, required in format 3 and for release-repository document comparisons; never resolved by a provider during admission.</param>
/// <param name="Expected">Expected current product hash, required in format 3.</param>
public sealed record ReleaseSubmitRequest(string Product, string Version, string? Repository, string By, string? Ref = null, string? Workflow = null, string? Reconciliation = null, string? Provider = null, IReadOnlyDictionary<string, string>? Settings = null, string? Commit = null, string? Expected = null)
{
    /// <summary>The submitting client's full informational version, including its source commit; required in format 3.</summary>
    public string? ClientBuild { get; init; }

    /// <summary>Release line; omitted means current.</summary>
    public string? Line { get; init; }

    /// <summary>Publication channel; omitted means stable.</summary>
    public string? Channel { get; init; }

    /// <summary>RFC 3339 end of support, required only for lts.</summary>
    public string? EndOfSupport { get; init; }

    /// <summary>Exact published release of this product carried across from another line.</summary>
    public ReleaseBackportReference? BackportOf { get; init; }

    /// <summary>
    /// When true, declared security reports are not read for this request: a declaration alone answers with the single held
    /// objection that names nothing. The MCP server sets it for every connection that does not act as the operator. It can only
    /// narrow what a caller learns, never widen it.
    /// </summary>
    public bool SecurityReportsUnread { get; init; }
}

/// <summary>An exact release revision carried across from another line.</summary>
/// <param name="Id">Published release record id.</param>
/// <param name="Hash">Exact release hash.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseBackportReference(string Id, string Hash);

/// <summary>One submission objection and the action needed before trying again.</summary>
/// <param name="Code">Stable diagnostic code.</param>
/// <param name="Location">Portable subject of the objection.</param>
/// <param name="Message">What failed or is unavailable.</param>
/// <param name="NextAction">How to address it.</param>
public sealed record ReleaseObjection(string Code, string Location, string Message, string NextAction);

/// <summary>The exact inputs and measured retained-basis size of a read-only submission check.</summary>
/// <param name="Commit">Requested release commit.</param>
/// <param name="Expected">Expected product revision hash.</param>
/// <param name="ClientBuild">Client build identity supplied by the caller.</param>
/// <param name="RuntimeBuild">Runtime build identity used for comparison.</param>
/// <param name="BasisBytes">Serialized basis size, without retaining it.</param>
/// <param name="Objections">Every objection found, each with its next action.</param>
public sealed record ReleaseCheckDetails(string? Commit, string? Expected, string? ClientBuild, string RuntimeBuild, long BasisBytes, IReadOnlyList<ReleaseObjection> Objections);

/// <summary>
/// Observe a release's run, draft and publication and record what settled; or cancel an intent that had no effect. The operation
/// is found by its provider and destination, or by the product and version, or (as in 0.3.0) by the destination alone when one
/// current operation matches; it is observed through the provider it records.
/// </summary>
/// <param name="Version">The version.</param>
/// <param name="Repository">The destination (for GitHub, owner/name).</param>
/// <param name="By">Principal id recording the observation.</param>
/// <param name="Qualified">Platforms whose qualification is recorded on the candidate.</param>
/// <param name="Limitations">Known limitations recorded on the candidate.</param>
/// <param name="Signing">Signing state recorded on the candidate.</param>
/// <param name="Cancel">A reason that settles an intent never dispatched, or an outcome reconciled as having had no effect.</param>
/// <param name="Product">The product, to find the operation by product and version.</param>
/// <param name="Provider">The provider, to find the operation by provider and destination.</param>
public sealed record ReleaseObserveRequest(string Version, string? Repository, string By, IReadOnlyList<string>? Qualified = null, IReadOnlyList<string>? Limitations = null, string Signing = "unsigned developer build", string? Cancel = null, string? Product = null, string? Provider = null)
{
    /// <summary>Draft-deletion intent id to observe after the operator records dispatch; observes no build or publication.</summary>
    public string? Withdrawal { get; init; }

    /// <summary>Claim the exact stopped release as the operator after rendered approval and verified non-dispatch.</summary>
    public string? Resume { get; init; }

    /// <summary>Show the recovery state and authorized rendering without signing, recording or calling a provider.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreviewRecovery { get; init; }

    /// <summary>Fence local resumption and check the original provider when an external dispatch may have occurred.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reconcile { get; init; }

    internal bool IsRecovery => PreviewRecovery || Resume is not null || Reconcile;
}

/// <summary>A setting a provider declares.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Summary">What it is.</param>
/// <param name="Required">Whether an operation is refused without it.</param>
/// <param name="Default">The provider's own default, or null.</param>
public sealed record ProviderSettingRow(string Name, string Summary, bool Required, string? Default);

/// <summary>A provider or adapter implementation available to the runtime on its machine, with what it declares.</summary>
/// <param name="Provider">The provider or adapter it serves: for example github-releases, or git.</param>
/// <param name="Kind">release, source, launcher (from 0.6.0, a coding-agent launcher) or workspace (from 0.6.0).</param>
/// <param name="Implementation">The implementation id, for example github-releases-gh.</param>
/// <param name="Contract">The versioned contract it implements.</param>
/// <param name="Status">candidate, implemented, qualified or available.</param>
/// <param name="Operations">The operations it supports.</param>
/// <param name="Limitations">What it does not do.</param>
/// <param name="Settings">The settings an operation through it takes.</param>
/// <param name="Destination">The setting that names the destination, or null.</param>
/// <param name="Locations">The resource location keys it serves.</param>
/// <param name="Execution">Launcher execution capabilities; absent for other provider kinds.</param>
public sealed record ProviderRow(string Provider, string Kind, string Implementation, string Contract, string Status, IReadOnlyList<string> Operations, IReadOnlyList<string> Limitations, IReadOnlyList<ProviderSettingRow> Settings, string? Destination, IReadOnlyList<string> Locations, JsonElement? Execution = null);

/// <summary>
/// The outcome of a release operation: what was recorded and what the provider showed, never more. Ok is true when the request
/// advanced as asked or there is nothing to record yet; false when the attempt ended refused, failed or uncertain. A problem
/// means nothing could proceed (with findings when a record was rejected).
/// </summary>
/// <param name="Identity">The operation's identity (provider:repository:tag).</param>
/// <param name="Status">The status of the operation, or of the release once one is recorded, after this call.</param>
/// <param name="Message">What happened and the permitted next step, in words.</param>
/// <param name="Ok">Whether the request advanced as asked or there is nothing to record yet.</param>
/// <param name="Operation">The operation revision written by this call.</param>
/// <param name="Candidate">The candidate release record written by this call.</param>
/// <param name="Release">The published release revision written by this call.</param>
/// <param name="ReleaseId">The id of the release record already on record for this version.</param>
/// <param name="Run">The workflow run identified.</param>
/// <param name="Pending">What is still outstanding when nothing settled.</param>
/// <param name="Publish">The operator's manual publication command; the runtime never runs it.</param>
/// <param name="PublishedAt">When the release was observed published.</param>
/// <param name="Url">Where the release or run is.</param>
/// <param name="Problem">Why nothing could proceed.</param>
/// <param name="Policies">Fresh server evaluation at the last admission boundary, including any refused holds.</param>
/// <param name="BasisEvidence">Retained basis object hashes in evaluation order, also pinned by the operation's ordinary evidence.</param>
public sealed record ReleaseResponse(string Identity, string Status, string Message, bool Ok, RecordWritten? Operation = null, RecordWritten? Candidate = null, RecordWritten? Release = null, string? ReleaseId = null, string? Run = null, string? Pending = null, string? Publish = null, string? PublishedAt = null, string? Url = null, Problem? Problem = null, PolicyResponse? Policies = null, IReadOnlyList<string>? BasisEvidence = null)
{
    /// <summary>Present only for a read-only submission check; a passing check grants no dispatch authority.</summary>
    public ReleaseCheckDetails? Check { get; init; }

    /// <summary>The history checkpoint with trigger release that the submission wrote before its check, in an estate that adopted checkpoints (0.9.2); absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TriggeredCheckpoint? Checkpoint { get; init; }

    /// <summary>The release's exact exposure stop and its authorized next action.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReleaseRecovery? Recovery { get; init; }
}

/// <summary>The exact release stop, current request and recovery decision of the runtime.</summary>
/// <param name="StopOperation">Original stopped operation id.</param>
/// <param name="Request">Current operator request id, when visible and available.</param>
/// <param name="Evidence">Verified non-dispatch, possible dispatch, claimed, canceled, or settled.</param>
/// <param name="NextAction">Review, resume, reconcile, or none.</param>
public sealed record ReleaseRecovery(string StopOperation, string? Request, string Evidence, string NextAction)
{
    /// <summary>The exact hash of the current operator request, when available.</summary>
    public string? RequestHash { get; init; }

    /// <summary>The exact proposed operator approval, returned by an authorized recovery preview.</summary>
    public JsonElement? Rendering { get; init; }
}

/// <summary>
/// Start a coding agent's run on an assignment through a launcher (the worker contract, vericairn.worker/1): the runtime prepares a
/// workspace on a work branch of the repository, records the run's intent with its cap from the goal's budget, launches the harness
/// with the brief and the MCP server for the agent's principal, observes it and settles it. It accepts nothing.
/// </summary>
/// <param name="Assignment">The assignment, whose contributor is the agent.</param>
/// <param name="Launcher">The launcher, for example claude-code, codex or generic.</param>
/// <param name="Agent">The agent principal the harness acts for: the assignment's contributor.</param>
/// <param name="By">The principal recording the run: the operator, the goal's sponsor when the sponsor is a person, or a principal with the local-engineering scope.</param>
/// <param name="Repository">The repository resource whose clone, registered on the runtime's machine, the workspace is made from.</param>
/// <param name="Goal">The goal the run is charged to, when the assignment's work belongs to more than one active goal.</param>
/// <param name="Branch">The work branch; work/ and the work order's key when omitted.</param>
/// <param name="Base">What a new work branch starts from; the clone's HEAD when omitted.</param>
/// <param name="WallMinutes">The run's cap in wall minutes; what remains of the goal's budget when omitted, and never more.</param>
/// <param name="Settings">The launcher's settings by name, for example command.</param>
/// <param name="Configuration">Named local launcher configuration; the launcher identity when omitted.</param>
/// <param name="Execution">Explicit execution choices; never ambient defaults.</param>
/// <param name="Allocation">Input tokens and output reserve, separate from measured usage; optional maxBytes bounds the context payload independently.</param>
/// <param name="ContextPackage">Optional expected hash of the assembled run context; the intent always pins the actual package.</param>
public sealed record RunStartRequest(string Assignment, string Launcher, string Agent, string By, string Repository, string? Goal = null, string? Branch = null, string? Base = null, long? WallMinutes = null, IReadOnlyDictionary<string, string>? Settings = null, string? Configuration = null, JsonElement? Execution = null, JsonElement? Allocation = null, string? ContextPackage = null)
{
    /// <summary>Up to five search queries whose top three new candidates each join the run's package as optional sources; the intent records each selection.</summary>
    public IReadOnlyList<string>? Search { get; init; }

    /// <summary>An optional exact saved prompt, recorded with the admitted intent and included in its measured brief.</summary>
    public PromptSelection? Prompt { get; init; }
}

/// <summary>A human requests local native harness probes and a signed exact-version qualification; no agent is launched.</summary>
/// <param name="Launcher">codex or claude-code.</param>
/// <param name="By">A human operator or human holding qualify.</param>
/// <param name="Settings">Local launcher settings, never stored in the qualification.</param>
public sealed record HarnessQualifyRequest(string Launcher, string By, IReadOnlyDictionary<string, string>? Settings = null)
{
    /// <summary>Refuse unless every required confinement channel was blocked by the installed harness.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireConfinement { get; init; }
}

/// <summary>Ask a run to stop.</summary>
/// <param name="By">The principal asking.</param>
/// <param name="Reason">Why.</param>
/// <param name="GraceSeconds">How long the harness has to stop once the stop is transmitted before its process tree is killed; the worker's default when omitted.</param>
public sealed record RunStopRequest(string By, string? Reason = null, int? GraceSeconds = null)
{
    /// <summary>The operation revision required for a stop requested from a reviewed observation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedOperationHash { get; init; }

    /// <summary>The exact reason marking the earlier stop, when reviewed zero-grace containment follows a cancel.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedStopReason { get; init; }
}

/// <summary>Settle an exited run from the worker's retained observation.</summary>
/// <param name="By">A principal permitted to stop the run.</param>
public sealed record RunSettleRequest(string By)
{
    /// <summary>
    /// Confirms that no branch or copy of the estate holds a settlement for the run. Required to settle a run whose
    /// retained observation is already marked settled while these records hold none, because the settlement may sit on
    /// a branch not yet merged; without it that settlement stays unresolved.
    /// </summary>
    public bool RecordsChecked { get; init; }
}

/// <summary>The result of recovering a run's unrecorded settlement.</summary>
/// <param name="Run">The original run's id.</param>
/// <param name="Status">The recorded operation status, or none when no run was resolved.</param>
/// <param name="Message">What was recorded or why recovery remains unresolved.</param>
/// <param name="Ok">Whether the settlement was recorded.</param>
/// <param name="Operation">The settlement revision written.</param>
/// <param name="Problem">Why no settlement was written.</param>
public sealed record RunSettleResponse(string Run, string Status, string Message, bool Ok, RecordWritten? Operation = null, Problem? Problem = null);

/// <summary>List settled open unconfined runs, or reconcile the complete list at its exact settlement pins.</summary>
/// <param name="By">The person acting, or the root operator when omitted.</param>
/// <param name="Settlements">Omit to preview. To reconcile, supply every exact settlement pin from that preview.</param>
public sealed record RunReconcileRequest(string? By = null, IReadOnlyList<string>? Settlements = null)
{
    /// <summary>On a device-authenticated connection, prepare the pinned observation for this verified presence device.</summary>
    public string? PresenceDevice { get; init; }
}

/// <summary>A settled, unconfined run with an open interval and its recorded exit observation.</summary>
/// <param name="Run">The run's original id.</param>
/// <param name="Status">The current terminal status.</param>
/// <param name="Settlement">The exact operation revision pin.</param>
/// <param name="ObservedAt">The time in the retained record's observation.</param>
/// <param name="Observation">The settlement's recorded observation.</param>
public sealed record RunReconcileItem(string Run, string Status, string Settlement, string? ObservedAt, string? Observation)
{
    /// <summary>The principal that wrote the exit observation.</summary>
    public string? ObservedBy { get; init; }

    /// <summary>The runtime's process-boundary liveness check for this entry.</summary>
    public string? Liveness { get; init; }
}

/// <summary>The preview or batch reconciliation result.</summary>
/// <param name="By">The principal selected.</param>
/// <param name="Runs">The settled open runs in the preview or reconciled batch.</param>
/// <param name="Written">The single reconciliation record, when written.</param>
/// <param name="Problem">The reason the request was refused or could not finish.</param>
public sealed record RunReconcileResponse(string? By, IReadOnlyList<RunReconcileItem> Runs, RecordWritten? Written = null, Problem? Problem = null)
{
    /// <summary>The number of open unconfined runs, including those whose process boundary could not be observed gone.</summary>
    public int OpenRuns { get; init; }

    /// <summary>The exact observation a paired presence device can sign through the signed-record route.</summary>
    public RecordPrepared? Prepared { get; init; }

    /// <summary>Whether the requested preview, preparation or write completed.</summary>
    public bool Ok => Problem is null;
}

/// <summary>
/// A stop's facts, each one present only once observed: requested, transmitted to the harness, acknowledged by it, escalated, and
/// observed as contained. A stop that is not observed is reported as requested.
/// </summary>
/// <param name="RequestedAt">When it was asked.</param>
/// <param name="RequestedBy">The principal that asked, or worker for a cap the run reached.</param>
/// <param name="Reason">Why, when given.</param>
/// <param name="TransmittedAt">When the worker delivered it to the harness.</param>
/// <param name="Transmission">How it was delivered.</param>
/// <param name="AcknowledgedAt">When the harness acknowledged it.</param>
/// <param name="Acknowledgment">How it acknowledged it.</param>
/// <param name="EscalatedAt">When the worker escalated it, the harness not having stopped within the grace period.</param>
/// <param name="Escalation">What the escalation did.</param>
/// <param name="ContainedAt">When the worker observed the whole launch boundary exited.</param>
public sealed record RunStop(string RequestedAt, string RequestedBy, string? Reason = null, string? TransmittedAt = null, string? Transmission = null, string? AcknowledgedAt = null, string? Acknowledgment = null, string? EscalatedAt = null, string? Escalation = null, string? ContainedAt = null)
{
    /// <summary>The furthest fact observed: contained, escalated, acknowledged, transmitted or requested.</summary>
    [JsonIgnore]
    public string State => ContainedAt is not null ? "contained" : EscalatedAt is not null ? "escalated" : AcknowledgedAt is not null ? "acknowledged" : TransmittedAt is not null ? "transmitted" : "requested";
}

/// <summary>What starting a run observed and recorded. An uncertain launch retains its reservation even without established supervision.</summary>
/// <param name="Run">The run's id: its intent's record id, once recorded.</param>
/// <param name="Status">The run's operation status after this call: dispatched when launched.</param>
/// <param name="Message">What happened and what follows, in words.</param>
/// <param name="Ok">Whether launch was observed and supervision established.</param>
/// <param name="Operation">The latest operation revision written.</param>
/// <param name="Cap">The run's cap, as its intent records it.</param>
/// <param name="Workspace">The workspace, a repository and branch.</param>
/// <param name="Problem">Why start was refused or failed, when reported.</param>
public sealed record RunResponse(string Run, string Status, string Message, bool Ok, RecordWritten? Operation = null, JsonElement? Cap = null, string? Workspace = null, Problem? Problem = null)
{
    /// <summary>From 0.9.4 (CODE-73): the overlaps run admission found between the run's assignment and the active assignments, each a sentence; absent when there is none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Notices { get; init; }
}

/// <summary>What asking a run to stop observed: the stop's facts, the furthest one its state.</summary>
/// <param name="Run">The run.</param>
/// <param name="State">requested, transmitted, acknowledged, escalated or contained.</param>
/// <param name="Message">What was observed, in words.</param>
/// <param name="Ok">Whether the request stands; a stop that was not observed stands as requested.</param>
/// <param name="Stop">The stop's facts.</param>
/// <param name="Problem">Why no stop was asked.</param>
public sealed record RunStopResponse(string Run, string State, string Message, bool Ok, RunStop? Stop = null, Problem? Problem = null);

/// <summary>Event-stream liveness observed by the worker, never asserted by the harness.</summary>
/// <param name="StallSeconds">Silence limit; attention at one limit and stop at two.</param>
/// <param name="LastEventAt">When stdout last produced an event, or launch before any event.</param>
/// <param name="AttentionAt">When the worker first observed silence reach the limit.</param>
/// <param name="Attention">The attention ask, once recorded.</param>
/// <param name="StoppedAt">When the worker stopped the run for twice-limit silence.</param>
public sealed record RunLiveness(int StallSeconds, string LastEventAt, string? AttentionAt = null, string? Attention = null, string? StoppedAt = null);

/// <summary>The worker's comparison of workspace files before and after the run, against the assignment's permitted paths.</summary>
/// <param name="Changed">Files added, removed or changed, including committed, untracked and ignored files.</param>
/// <param name="OutsideCount">How many changed paths fall outside the permitted paths.</param>
/// <param name="Outside">Repository-relative outside paths, at most one thousand; unsafe names are represented by their hash.</param>
/// <param name="Problem">Why the audit could not establish the whole scope, when unavailable or incomplete.</param>
public sealed record RunScope(int Changed, int OutsideCount, IReadOnlyList<string> Outside, string? Problem = null);

/// <summary>A bounded worker observation of a run; raw commands, paths and credential values are never included.</summary>
/// <param name="Code">The kind of observation.</param>
/// <param name="Severity">warning needs attention; critical asks the existing stop path to contain the run.</param>
/// <param name="At">When the worker first observed this signal.</param>
/// <param name="Summary">A portable description of the observation.</param>
/// <param name="Fingerprint">A hash of an action's identity and input, if relevant.</param>
/// <param name="Count">How many occurrences triggered the signal.</param>
/// <param name="Attention">The ask recording the attention item, once written.</param>
public sealed record RunSignal(string Code, string Severity, string At, string Summary, string? Fingerprint = null, int Count = 1, string? Attention = null);

/// <summary>One agent run as the records and this machine show it.</summary>
/// <param name="Run">The run's id: its intent's record id.</param>
/// <param name="Identity">Its operation's identity.</param>
/// <param name="Launcher">The launcher it ran through.</param>
/// <param name="Agent">The agent principal.</param>
/// <param name="Assignment">The assignment it carried.</param>
/// <param name="Goal">The goal it is charged to.</param>
/// <param name="Workspace">The workspace, a repository and branch.</param>
/// <param name="Status">Its operation's status.</param>
/// <param name="Cap">Its cap, recorded before it started.</param>
/// <param name="Usage">Its observed usage once settled, with the units not reported.</param>
/// <param name="Charged">What it is charged, by unit: its usage, its cap for what was not reported, and its whole cap while in flight.</param>
/// <param name="Stop">A stop's facts, recorded or observed here.</param>
/// <param name="Heartbeat">When the worker on this machine last observed it running.</param>
/// <param name="Observed">Whether a worker on this machine observes it now.</param>
/// <param name="Scope">The settlement's workspace scope audit.</param>
/// <param name="Signals">Worker observations from the harness event stream, with no raw arguments.</param>
/// <param name="Liveness">The worker's event-stream observation and any stall attention.</param>
/// <param name="Generic">Whether it ran through a generic launcher, which is not complete agent support.</param>
/// <param name="Execution">Immutable admitted execution snapshot, absent on older runs.</param>
/// <param name="ExecutionObserved">Reported execution facts, adapter byte measurements and unknowns; local observations while running, recorded facts at settlement.</param>
public sealed record RunRow(string Run, string Identity, string Launcher, string? Agent, string? Assignment, string? Goal, string? Workspace, string Status, JsonElement Cap, JsonElement? Usage, JsonElement Charged, RunStop? Stop, string? Heartbeat, bool Observed, bool Generic, RunLiveness? Liveness = null, RunScope? Scope = null, IReadOnlyList<RunSignal>? Signals = null, JsonElement? Execution = null, JsonElement? ExecutionObserved = null)
{
    /// <summary>The recorded worker installation. Older intents do not name their machine.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Machine { get; init; }

    /// <summary>The agent's reporting status beside, never substituted for, worker liveness.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RequestedProgress? RequestedProgress { get; init; }

    /// <summary>The exact operation revision at this run read, for a reviewed intervention.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OperationHash { get; init; }

    /// <summary>The id of the operation revision with this hash.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OperationRevision { get; init; }

    /// <summary>Pins for locally retained public retrieval originals, independent of access to their bytes.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RetainedSourcePins { get; init; }

    /// <summary>Local batch findings from an unrecorded settlement or reconciliation of a settled run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Problem? SettlementProblem { get; init; }
}

/// <summary>One unit of a goal's ledger.</summary>
/// <param name="Unit">wallMinutes, tokens or currency.</param>
/// <param name="Budget">What the goal's budget grants.</param>
/// <param name="Spent">What its runs are charged, runs in flight at their caps.</param>
/// <param name="Remaining">What remains.</param>
/// <param name="Currency">The currency, for currency.</param>
public sealed record LedgerUnit(string Unit, long Budget, long Spent, long Remaining, string? Currency = null);

/// <summary>A goal's agent-run ledger.</summary>
/// <param name="Goal">The goal's current revision.</param>
/// <param name="Title">Its title.</param>
/// <param name="Status">Its status.</param>
/// <param name="Units">Each charged unit its budget states.</param>
/// <param name="InFlight">Its runs in flight.</param>
/// <param name="Concurrency">How many may be in flight at once.</param>
/// <param name="AttemptsPerStep">How many runs each step may have.</param>
/// <param name="Fenced">Why a new run of it would not start now; empty when one would.</param>
public sealed record LedgerRow(string Goal, string? Title, string Status, IReadOnlyList<LedgerUnit> Units, int InFlight, int Concurrency, int AttemptsPerStep, IReadOnlyList<string> Fenced)
{
    /// <summary>The same fences with stable refusal codes.</summary>
    public IReadOnlyList<RunFence> Refusals { get; init; } = [];
}

/// <summary>The agent runs and the ledgers of the goals they are charged to.</summary>
/// <param name="Runs">Every run, oldest first.</param>
/// <param name="Goals">The ledger of every goal with a run or active now.</param>
public sealed record RunsResponse(IReadOnlyList<RunRow> Runs, IReadOnlyList<LedgerRow> Goals)
{
    /// <summary>Open reading runs, grouped by the worker installation recorded at intent.</summary>
    public IReadOnlyList<ReadingRunsRow> ReadingRunsByMachine { get; init; } = [];

    /// <summary>Recorded outward effects waiting on an operator's review.</summary>
    public IReadOnlyList<ExposureStopRow> ExposureStops { get; init; } = [];

    /// <summary>Recent exposure refusals observed by the responding worker installation.</summary>
    public IReadOnlyList<ExposureRefusalRow> ExposureRefusals { get; init; } = [];
}

/// <summary>Plan or apply an upgrade.</summary>
/// <param name="Version">Target version.</param>
/// <param name="By">Applying principal (unless check).</param>
/// <param name="Check">Plan only.</param>
public sealed record UpgradeRequest(string Version, string? By, bool Check)
{
    /// <summary>Explicitly change the followed line. Null preserves the manifest's line.</summary>
    public string? Line { get; init; }

    /// <summary>Explicitly change the followed channel. Null preserves the manifest's channel.</summary>
    public string? Channel { get; init; }

    /// <summary>Optional directory of downloaded release evidence on the runtime's machine; no path is recorded.</summary>
    public string? From { get; init; }

    /// <summary>The invoking command line's full build identity, checked against the runtime before observing a dependency.</summary>
    public string? ClientBuild { get; init; }

    /// <summary>From 0.9.4 (FIX-145): the explicit confirmation of a one-way upgrade, which the previous release cannot read after; refused without it.</summary>
    public bool OneWay { get; init; }

    /// <summary>The reviewed digest of a checked-change inventory recovery for the installed release.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConfirmCheckedChangeInventory { get; init; }

    /// <summary>Held heads the root operator identified as revisions that arrived after the pin moved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ExcludeCheckedChangeHeads { get; init; }

    /// <summary>Held heads with a later claimed time that the root operator confirmed were present at the pin move.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? IncludeCheckedChangeHeads { get; init; }

    /// <summary>Legacy heads whose shared repository declarations the root operator chose to remove.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RemoveCheckedChangeDeclarations { get; init; }
}

/// <summary>An upgrade plan, and whether it was applied.</summary>
/// <param name="FromPin">Pin before.</param>
/// <param name="ToPin">Pin after.</param>
/// <param name="FromFormat">Format before.</param>
/// <param name="ToFormat">Format after.</param>
/// <param name="Migrations">Migrations.</param>
/// <param name="Release">Release record id.</param>
/// <param name="Artifacts">Artifact hash per platform.</param>
/// <param name="Applied">Whether applied.</param>
/// <param name="Migration">The migration record, when applied.</param>
/// <param name="Anchored">The admissions recorded without a signature that the move to record format 2 anchors, by id; the migration that lists them is signed by the operator or a principal with the 'administer' scope.</param>
public sealed record UpgradeResponse(string FromPin, string ToPin, long FromFormat, long ToFormat, IReadOnlyList<string> Migrations, string Release, IReadOnlyDictionary<string, string> Artifacts, bool Applied, RecordWritten? Migration, IReadOnlyList<string>? Anchored = null)
{
    /// <summary>The history checkpoint with trigger upgrade written in the same batch as the migration, in an estate that adopted checkpoints, or why none could be (0.9.2); absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TriggeredCheckpoint? Checkpoint { get; init; }

    /// <summary>The followed line after applying this plan.</summary>
    public string Line { get; init; } = "current";

    /// <summary>The followed channel after applying this plan.</summary>
    public string Channel { get; init; } = "stable";

    /// <summary>
    /// The generated members, by path, that the upgrade rewrites to its generators' current bytes, or rewrote when applied: each held
    /// exactly what an earlier implementation of its generator wrote for the same sources. A member edited by hand is never listed or rewritten.
    /// </summary>
    public IReadOnlyList<string> Regenerated { get; init; } = [];

    /// <summary>
    /// From 0.9.4 (FIX-145): whether the release the estate was pinned to before can still read it after, and how to return to that release,
    /// with the restore point an applied upgrade recorded. Absent from older runtimes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpgradeReturn? Return { get; init; }

    /// <summary>The held revisions and the root operator's proposed choices for an interrupted checked-change upgrade.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CheckedChangeRecoveryPlan? CheckedChangeRecovery { get; init; }
}

/// <summary>A reviewed checked-change inventory proposal. Local basis differences are advisory.</summary>
public sealed record CheckedChangeRecoveryPlan(string Confirmation, IReadOnlyList<CheckedChangeRecoveryProduct> Products,
    IReadOnlyList<string> BasisDifferences, IReadOnlyList<string> Conflicts)
{
    /// <summary>Branches excluded by reconciliations claimed before the pin move.</summary>
    public IReadOnlyList<CheckedChangeRecoveryWithdrawal> Withdrawals { get; init; } = [];
}

/// <summary>A held revision and its disposition in the proposed inventory.</summary>
public sealed record CheckedChangeRecoveryProduct(string Name, string Revision, string Hash, JsonElement? Declaration, string Disposition);

/// <summary>The root of an excluded branch and the exact reconciliation that withdrew it.</summary>
public sealed record CheckedChangeRecoveryWithdrawal(string Name, string Revision, string Hash, string Reconciliation,
    string ReconciliationHash, string By, string ClaimedAt);

/// <summary>A reconcile task.</summary>
/// <param name="Code">Code.</param>
/// <param name="Location">Location.</param>
/// <param name="Message">Message.</param>
public sealed record ReconcileTask(string Code, string Location, string Message);

/// <summary>One object held.</summary>
/// <param name="Hash">Hash.</param>
public sealed record ObjectRow(string Hash);

/// <summary>The outcome of storing an object.</summary>
/// <param name="Hash">Hash.</param>
/// <param name="Bytes">Size.</param>
/// <param name="Store">Store kind.</param>
public sealed record ObjectStored(string Hash, long Bytes, string Store);

/// <summary>Write a verified export of the estate to a path on the runtime's machine.</summary>
/// <param name="Output">Path of the export file to create; never overwritten.</param>
/// <param name="By">Principal recorded as the exporter.</param>
public sealed record ExportRequest(string Output, string? By = null);

/// <summary>What an export carried.</summary>
/// <param name="Id">Export id.</param>
/// <param name="Estate">Estate id.</param>
/// <param name="CreatedAt">When.</param>
/// <param name="Profile">Storage profile.</param>
/// <param name="Records">Record count.</param>
/// <param name="Objects">Object count.</param>
/// <param name="Documents">Document count.</param>
/// <param name="InventoryHash">Hash of the inventory.</param>
/// <param name="Output">Where the file was written on the runtime's machine.</param>
/// <param name="HadErrors">Whether the estate had errors when exported.</param>
public sealed record ExportResponse(string Id, string Estate, string CreatedAt, string Profile, int Records, int Objects, int Documents, string InventoryHash, string Output, bool HadErrors);

/// <summary>Current decisions: the human list and the machine form.</summary>
/// <param name="Text">Rendered list.</param>
/// <param name="Json">Machine form.</param>
public sealed record DecisionsResponse(string Text, JsonElement Json);

/// <summary>One decision rendered cleanly, with its body.</summary>
/// <param name="Text">Rendered decision.</param>
/// <param name="Body">The record body.</param>
public sealed record DecisionResponse(string Text, JsonElement Body);

/// <summary>JSON conventions shared by the daemon and the SDK.</summary>
public static class ProtocolJson
{
    /// <summary>Camel-case names, no indentation, strings for enums.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
