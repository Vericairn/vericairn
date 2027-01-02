// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Templates;
using Vericairn.Records.Types;
using Vericairn.Records.Updates;
using Vericairn.Runtime.Objects;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Portability;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Upgrade;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

/// <summary>
/// The one implementation of the estate operations: the daemon serves it over the API and the CLI embeds it when no daemon owns
/// the estate. Every operation loads the current records first, evaluates authority through the record validators, and signs new
/// records with the author's admitted device held on this machine.
/// </summary>
public sealed partial class EstateService : IEstateApi, IDisposable
{
    // The gate serializes this service's readers and writers through judgment and commit. Another service instance or an embedded CLI
    // process, whatever its home, is held off by the working tree's write lock, which every write takes inside the gate from judgment
    // until its records are stored (FIX-99); a repository sync is not. Daemon discovery is not a writer lease.
    private readonly object gate = new();
    private readonly EstateSession session;
    private readonly EstateRecordAccess recordAccess;
    private readonly RunAdmissionService runAdmission;
    private readonly RunDispatchService runDispatch;
    private readonly ReleaseCoordinationService releaseCoordination;
    private readonly string startedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);

    private EstateService(EstateSession session)
    {
        Reading.LocalCompanions.EnsureRegistered();
        this.session = session;
        session.Written = ObserveMcpWrite;
        recordAccess = new EstateRecordAccess(gate, session,
            (draft, model) => WriteLocked(draft, model),
            (draft, model) => AuthorLocked(draft, model),
            StoreTogetherLocked, LoadWith, RequestDeviceRefusal, CheckReleaseRecord, HeldSigner, WriteCheckpointLocked, HistoryObjections, presence, SignsWithPresence,
            ReportedPresence);
        runAdmission = new RunAdmissionService(recordAccess, () => Providers, () => WorkerOptions,
            (model, files, order, goal, maxBytes, recipient, assignment, promptUse, searches, agent) =>
                BriefLocked(model, files, order, checkBatches: false, maxBytes: maxBytes, profile: Communication(recipient, recipient is null ? null : assignment), promptUse: promptUse, progressGoal: goal, searches: searches, principal: agent, assigned: assignment),
            PreparePrompt, McpSessionWrites, ReadCutEvidence);
        session.VerifyRecordedCut = RecordedCutCounts;
        session.VerifyProposedCut = ProposedCutCounts;
        session.VerifyStoppedChangeCancellation = CountsEffectCancellation;
        session.DescribeHeldOperatorRequest = HeldOperatorRequestDisposition;
        session.DescribePendingEffects = PendingEffectDispositions;
        session.MatchExternalEvidence = (name, record, criteria, reads) => Providers.MatchExternalEvidence(name, record, criteria, reads);
        recordAccess.Sessions = PresenceSessions;
        releaseCoordination = new ReleaseCoordinationService(recordAccess, () => Providers, Record, NewRecordWith,
            (draft, current, checks) => WriteLocked(draft, current, publicationObservation: checks),
            AssessReleasePolicies, SerializeReleaseBasis, RetainReleaseBasis, () => PolicyClock.GetUtcNow(), boundary => ReleaseBoundary?.Invoke(boundary),
            stage => ReleaseJournalBoundary?.Invoke(stage),
            SecurityReportObjections, () => ReleaseBasisBound, SetPreparedOutwardExposure, EnsureOutwardExposureRequest,
            ReleaseRecoveryOperator, CurrentOutwardStopRequest,
            (model, stopped, by) => CurrentOutwardStopApproval(model, stopped, by), RenderReleaseRecovery, ReleaseBasis);
        runDispatch = new RunDispatchService(recordAccess, runAdmission, () => Providers, () => WorkerOptions,
            releaseCoordination.StatusRecovery);
    }

    /// <summary>
    /// The implementations this service may reach, as its host registered them; the process's registry unless a host gives another.
    /// The runtime registers none of its own: an operation through a provider with no implementation here is refused.
    /// </summary>
    public ProviderRegistry Providers { get; set; } = ProviderRegistry.Current;

    /// <summary>Repository root.</summary>
    public string Root => session.Root;

    /// <summary>The session this service owns.</summary>
    public EstateSession Session => session;

    /// <summary>Opens the estate at a root; throws when it is not an estate.</summary>
    public static EstateService Open(string root) => Open(root, null);

    // Worker options given here apply from the start, so startup settlement recovery uses them (its clock, for tests).
    internal static EstateService Open(string root, WorkerOptions? workerOptions) => Open(root, workerOptions, null);

    // A test opens two runtimes with different homes on one working tree in one process; a host uses the process's home.
    internal static EstateService Open(string root, WorkerOptions? workerOptions, string? home) => Open(root, workerOptions, home, oneShot: false, judgments: null);

    /// <summary>
    /// From 0.9.4 (FIX-148): opens the runtime of one command that runs and ends, as the command line hosts it without a daemon: the model
    /// its opening judges is kept for the command's later loads while the records and the manifest are unchanged and the runtime has
    /// written nothing (<see cref="EstateSession.KeepsJudgment"/>), so the command judges the estate once. Long-lived hosts open with
    /// <see cref="Open(string)"/> and judge at every load.
    /// </summary>
    internal static EstateService OpenOneShot(string root) => Open(root, null, null, oneShot: true, judgments: null);

    /// <summary>
    /// Opens a runtime as <see cref="Open(string, WorkerOptions?, string?)"/> does, one-shot or not, counting its judgments in a given
    /// context (a test's, with fresh signature tables) or in a new one reading the process's tables.
    /// </summary>
    internal static EstateService Open(string root, WorkerOptions? workerOptions, string? home, bool oneShot, JudgmentContext? judgments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!EstateFiles.Exists(root, EstateLayout.ManifestPath))
        {
            throw new InvalidOperationException($"{Path.GetFullPath(root)} is not an estate root (no {EstateLayout.ManifestPath}).");
        }

        var service = new EstateService(EstateSession.Open(root, false, home ?? VericairnHome.Path(), judgments));
        try
        {
            // Chosen before the opening judges, so its judgment is the one the command keeps.
            service.session.KeepsJudgment = oneShot;
            if (workerOptions is not null) service.WorkerOptions = workerOptions;
            service.JudgeInterruptedBatches();
            // One judgment of the estate serves both startup passes unless the first stores a settlement (FIX-136).
            EstateModel? judged = service.runDispatch.RecoverSettlements();
            long loads = service.session.Loads;
            service.runDispatch.ReconcileSettledAttention(judged);
            service.StartupJudgments = 1 + service.session.Loads - loads;
            return service;
        }
        // A failed opening, such as an unusable live store, releases the store and the writer lock before its diagnostic leaves.
        catch { service.Dispose(); throw; }
    }

    // Kept separate from retained-observation recovery: existing settlements need only their records.
    internal void ReconcileRunAttention() => runDispatch.ReconcileSettledAttention();

    /// <summary>
    /// How many times the opening's two run passes judged the estate themselves, apart from a settlement's own reads: one when the
    /// settlement recovery stored nothing and the attention reconciliation read its judgment, two when it stored a settlement.
    /// </summary>
    internal long StartupJudgments { get; private set; }

    /// <summary>Opens canonical records for a check without cache updates, batch recovery or creating durable state.</summary>
    internal static EstateService OpenReadOnly(string root) => new(EstateSession.Open(root, readOnly: true));

    /// <summary>The product version of this runtime.</summary>
    public static string Version =>
        typeof(EstateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>A test's stand-in for the release this runtime reports in its health, to act as a daemon of another release; the product version when null.</summary>
    internal string? ReportedVersion { get; set; }

    /// <inheritdoc />
    public HealthResponse Health() =>
        // From 0.9.4 (FIX-152) without the gate: every field is set when the runtime opens, so health answers while another call judges.
        new(ApiVersion.Current, ReportedVersion ?? Version, session.Manifest.Estate, session.Root, session.Profile, session.Manifest.RecordFormat, startedAt, Environment.ProcessId)
        { BoundRun = runMcpTicket.Value?[..26] };

    /// <inheritdoc />
    public StatusResponse Status() => Status(includeRunHistory: false);

    /// <inheritdoc />
    public StatusResponse Status(bool includeRunHistory) => Status(null, includeRunHistory);

    // The observer measures disjoint phases for the performance fixture without changing the response contract.
    internal StatusResponse Status(Action<string, TimeSpan>? observe, bool includeRunHistory = false)
    {
        using IDisposable stage = ClientOperationActivity.Stage("waiting to derive estate status");
        lock (gate)
        {
            ClientOperationActivity.Report("deriving status");
            using ViewRead view = BeginView();
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateModel judged = MeasureStatus("load-and-validate", session.Load, observe);
            EstateModel model = McpReadView(judged);
            PolicySections sections = SharedPolicySections(model, observe, judged);
            // Paired clients use this response to decide whether the device can proceed with a judgment.
            bool trusted = !McpActive && (requestDevice.Value is { Closed: false } || journal is not null && PresentsStatusAttention);
            FindingList checks = MeasureStatus("repository-and-section-checks", () => SectionChecks(model, McpChecks(judged, model, forView: true, trusted: trusted), sections), observe);
            IReadOnlyList<AgentRuns.Run> runs = AgentRuns.All(model);
            ExposureOrigins? origins = McpActive ? null : runAdmission.Origins(model);
            RunExposureRow[] exposures = origins is null ? [] : (includeRunHistory ? runs : origins.OpenRunIntervals())
                .Select(RunExposureStatus.Summary).ToArray();
            IReadOnlyList<ReadingRunsRow> reading = origins is null ? [] : RunExposureStatus.ReadingRuns(origins);
            IReadOnlyList<ExposureStopRow> stops = origins is null ? [] : RunExposureStatus.Stops(model, origins, releaseCoordination.StatusRecovery);
            var developmentBuilds = model.Current("device").Where(device => HasRecordedDevelopmentBuild(model, device) && SignatureChecks.IsAdmitted(model, device))
                .Select(device => new { id = model.Chain(device)[0], name = EstateModel.BodyString(device, "name") })
                .OrderBy(device => device.id, StringComparer.Ordinal).ToArray();
            JsonObject json = MeasureStatus("status-json", () =>
            {
                JsonObject result = JsonNode.Parse(EstateStatus.RenderJson(model, checks))!.AsObject();
                AddPolicySections(result, sections);
                result["agentRuns"] = JsonSerializer.SerializeToNode(exposures, ProtocolJson.Options);
                result["readingRunsByMachine"] = JsonSerializer.SerializeToNode(reading, ProtocolJson.Options);
                result["exposureStops"] = JsonSerializer.SerializeToNode(stops, ProtocolJson.Options);
                if (developmentBuilds.Length > 0) result["developmentBuildDevices"] = JsonSerializer.SerializeToNode(developmentBuilds, ProtocolJson.Options);
                return result;
            }, observe);
            // The attention projection is record-derived and uses the records' own time. The reading-run projection above
            // also uses this runtime's durable supervision evidence, so an unobserved terminal revision keeps its interval open.
            json["attention"] = MeasureStatus("attention", () => JsonSerializer.SerializeToNode(RequiredAttention(model,
                () => new ProgressResponse(string.Empty, JsonSerializer.Deserialize<JsonElement>(ProgressReport.RenderJson(model, null)), model.Findings.HasErrors),
                includeLocalObservations: false, requestsAt: FlowStops.RecordedTime(model)), ProtocolJson.Options), observe);
            var adapters = runs.Where(r => r.Latest.Body.TryGetProperty("executionObserved", out JsonElement facts)
                && facts.TryGetProperty("adapter", out _)).Select(r => new { run = r.Id, measurement = r.Latest.Body.GetProperty("executionObserved").GetProperty("adapter") }).ToArray();
            if (adapters.Length > 0) json["efficiencyAdapters"] = JsonSerializer.SerializeToNode(adapters, ProtocolJson.Options);
            string adapterText = adapters.Length == 0 ? string.Empty : "\nRecorded efficiency measurements:\n" + string.Join('\n', adapters.Select(a => "  run " + a.run + " " + AdapterPresentation.Describe(a.measurement))) + "\n";
            string developmentBuildText = developmentBuilds.Length == 0 ? string.Empty : "\nAndroid presence devices enrolled with the development signing key\n"
                + string.Join('\n', developmentBuilds.Select(device => $"  {device.id}  {device.name}")) + "\n";
            StatusResponse status = MeasureStatus("status-text-and-response", () =>
            {
                DateTimeOffset readAt = FlowClock.GetUtcNow();
                IReadOnlyList<FlowPosition.Position> liveRuns = FlowStops.Runs(model, readAt);
                return new StatusResponse(
                    EstateStatus.Render(model, checks, readAt, liveRuns) + RunExposureStatus.Render(exposures, reading, stops)
                    + adapterText + developmentBuildText + "\n" + PolicyPresentation.Render(sections.Policies, includeDiagnostics: false)
                    + "\n" + PolicyPresentation.Render(sections.Exceptions, includeDiagnostics: false)
                    + RenderCheckedChangeRelaxations(sections.CheckedChangeRelaxations)
                    + "\nWhat waits on the operator\n" + OperatorDutyText(sections),
                    Element(json), model.Findings.HasErrors || checks.HasErrors)
                {
                    RequestedProgress = CurrentRequestedProgress(model),
                    ExposureRefusals = !McpActive && runDispatch.ExposureRefusals() is { Count: > 0 } refusals ? refusals : null,
                    LiveWaitingWork = Element(FlowStops.LiveWaitingWorkJson(liveRuns, readAt)),
                };
            }, observe);
            // Status shows what the records say, so the records first observed are the pass it needs.
            return view.Complete(journal is null ? status : status with { EventsCursor = EventsCursorLocked(judged, null, new EventPass()) });
        }
    }

    private static T MeasureStatus<T>(string phase, Func<T> action, Action<string, TimeSpan>? observe)
    {
        // From 0.9.4 (FIX-152) each phase is also the stage a client operation stopped at its request limit names, where it has its own.
        using IDisposable stage = ClientOperationActivity.Stage(StatusStage(phase));
        if (observe is null) return action();
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        T result = action();
        observe(phase, System.Diagnostics.Stopwatch.GetElapsedTime(start));
        return result;
    }

    // The status phases that are stages of their own; the others are named by what they call (the judgment, the repository checks,
    // the required attention) or by the call around them.
    private static string? StatusStage(string phase) => phase switch
    {
        "policy-snapshot" => "reading the estate's policy basis",
        "policy-evaluation" => "evaluating the estate's policies",
        "writing-evaluation" => "evaluating the estate's writing rules and exceptions",
        "policy-views" => "presenting the policies, writing exceptions and operator duties",
        "status-json" or "status-text-and-response" => "rendering status",
        _ => null,
    };

    /// <inheritdoc />
    public ProgressResponse Progress()
    {
        lock (gate)
        {
            using ViewRead view = BeginView();
            EstateModel judged = session.Load();
            EstateModel model = McpReadView(judged);
            ProgressResponse progress = McpActive ? ProgressCore(model, McpChecks(judged, model, forView: true), judged) : SharedProgress(model);
            JsonObject json = JsonNode.Parse(progress.Json.GetRawText())!.AsObject();
            json["attention"] = JsonSerializer.SerializeToNode(RequiredAttention(model, () => progress), ProtocolJson.Options);
            return view.Complete(progress with { Json = Element(json), EventsCursor = EventsCursorLocked(judged, null, new EventPass { Runs = true }) });
        }
    }

    private ProgressResponse ProgressCore(EstateModel model, FindingList checks, EstateModel? judged = null)
    {
        using IDisposable stage = ClientOperationActivity.Stage("deriving progress");
        PolicySections sections = SharedPolicySections(model, judged: judged);
        checks = SectionChecks(model, checks, sections);
        JsonObject json = JsonNode.Parse(ProgressReport.RenderJson(model, checks))!.AsObject();
        AddPolicySections(json, sections);
        List<WorkProgressClaim> claims = ProgressClaims(model);
        json["agentClaims"] = JsonSerializer.SerializeToNode(claims, ProtocolJson.Options);
        List<RequestedProgress> requested = CurrentRequestedProgress(model);
        json["requestedProgress"] = JsonSerializer.SerializeToNode(requested, ProtocolJson.Options);
        List<RunRow> watched = Runs(model).Runs.Where(r => r.Signals is { Count: > 0 }).ToList();
        json["runSignals"] = JsonSerializer.SerializeToNode(watched.Select(r => new { r.Run, r.Status, r.Signals }), ProtocolJson.Options);
        string text = ProgressReport.Render(model, checks) + OperatorDutyText(sections) + "\n" + PolicyPresentation.Render(sections.Policies, includeDiagnostics: false)
            + "\n" + PolicyPresentation.Render(sections.Exceptions, includeDiagnostics: false) + RenderCheckedChangeRelaxations(sections.CheckedChangeRelaxations);
        if (claims.Count > 0)
        {
            text += "\nAgent progress claims (latest local notes; not worker observations or acceptance):\n"
                + string.Join('\n', claims.Select(c => $"  attempt {c.Attempt}, {c.Phase} ({(c.Completed ? "claimed complete" : "in progress")}) by {c.By}: {c.Note}" + (c.Record is null ? " [live state]" : $" [work-progress {c.Record}]"))) + "\n";
        }

        if (watched.Count > 0)
        {
            text += "\nWorker observations of agent runs:\n" + string.Join('\n', watched.SelectMany(r => r.Signals!.Select(s =>
                $"  run {r.Run} [{s.Severity} {s.Code}]: {s.Summary} [{(s.Attention is null ? "attention recording pending" : "ask " + s.Attention)}]"))) + "\n";
        }

        text += ProgressClaimPresentation.Render(requested);
        return new ProgressResponse(text, Element(json), model.Findings.HasErrors || checks.HasErrors);
    }

    // Use the already loaded model for all exact record references in this refresh. No per-item store reloads.
    private IReadOnlyList<CommunicationAttention> RequiredAttention(EstateModel model, Func<ProgressResponse> progress, bool includeLocalObservations = true, string? recipient = null, Func<RunsResponse>? runs = null, DateTimeOffset? requestsAt = null)
    {
        using IDisposable stage = ClientOperationActivity.Stage(AttentionStage);
        var cache = new Dictionary<string, RecordResponse>(StringComparer.Ordinal);
        RecordResponse Response(RecordEnvelope record)
        {
            if (!cache.TryGetValue(record.Id, out RecordResponse? response))
            {
                using JsonDocument document = JsonDocument.Parse(session.LoadedFile(record.ExpectedPath)?.Bytes ?? []);
                response = new RecordResponse(record.ExpectedPath, record.Id, record.Type, record.ComputedHash, ReportedCurrent(model, record), document.RootElement.Clone());
                cache.Add(record.Id, response);
            }
            return response;
        }
        return new AttentionDerivation(
            type => ReportedCurrent(model, type).Select(Response).ToList(),
            id => model.ById.TryGetValue(id, out RecordEnvelope? record) ? Response(record) : null,
            progress,
            recipient => new AsksResponse(Vericairn.Records.Estate.Asks.RenderText(model, recipient), JsonSerializer.Deserialize<JsonElement>(Vericairn.Records.Estate.Asks.RenderJson(model, recipient))),
            () => GoalView.Rows(model).Select(r => new GoalRow(r.Id, r.Hash, r.Title, r.Status, r.Sponsor, r.SponsorName)).ToList(),
            runs ?? (() => Runs(model, includeLocalObservations)),
            to => new OperatorRequestsResponse(string.Empty, Element(Vericairn.Records.Estate.OperatorRequests.Derive(model, to, requestsAt ?? FlowClock.GetUtcNow())), model.Findings.HasErrors)).Derive(recipient);
    }

    /// <inheritdoc />
    public FindingsResponse Validate()
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return ToFindings(model.Findings, $"{model.Records.Count} records");
        }
    }

    /// <inheritdoc />
    public FindingsResponse Check()
    {
        using IDisposable stage = ClientOperationActivity.Stage("waiting to check the estate");
        lock (gate)
        {
            ClientOperationActivity.Report("checking the estate's records and working tree");
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateFiles.ValidateTree(session.Root);
            EstateModel judged = session.Load();
            EstateModel model = McpReadView(judged);
            PolicySections sections = ReadPolicySections(model);
            var all = new FindingList();
            foreach (Finding finding in model.Findings.Concat(SectionChecks(model, McpChecks(judged, model), sections)))
            {
                all.Add(finding);
            }

            ReleasePinWarning.Add(model, all, new ReleaseUpdateStore().CachedRelease(), Version, PolicyClock.GetUtcNow());
            ClientOperationActivity.Report("checking the estate's record history");
            foreach (Finding finding in DeletedInGit(model))
            {
                all.Add(finding);
            }

            // The machine's memory of the newest history checkpoint it verified (design/signed-history.md § 7).
            foreach (Finding finding in RolledBack(model))
            {
                all.Add(finding);
            }

            if (Remembered(model) is { } remembered) all.Add(remembered);
            return ToFindings(all, $"{model.Records.Count} records") with { Policies = sections.Policies, WritingExceptions = sections.Exceptions };
        }
    }

    /// <summary>
    /// The check-time warning for the unwitnessed tail (design/signed-history.md § 7): each record file deleted in the checked-out commit's
    /// reachable history, absent here, that no counting checkpoint witnessed. A verified acknowledgment of the exact
    /// Git deletion is informational. It depends on the clone, so it stays out of the canonical status; a shallow clone reports it unavailable.
    /// </summary>
    private FindingList DeletedInGit(EstateModel model)
    {
        var findings = new FindingList();
        if (model.Manifest?.Profile != "repository-synced" || Providers.Source("git") is not { } git ||
            git.DeletedRecordFiles(model.Root) is not { } deletions) return findings;
        if (deletions.Shallow)
        {
            findings.Info("history.deleted-in-git", EstateLayout.RecordsDirectory, "Unavailable: this clone is shallow, so the record files deleted in its history cannot be listed. A full clone lists them.");
            return findings;
        }

        global::Vericairn.Records.History.HistoryState history = global::Vericairn.Records.History.SignedHistory.Of(model);
        var acknowledgments = GitDeletionAcknowledgments(model);
        foreach (RecordDeletion deletion in deletions.Deleted)
        {
            string id = Path.GetFileNameWithoutExtension(deletion.Path);
            if (model.FilePaths?.Contains(deletion.Path) == true || model.ById.ContainsKey(id) || history.IsWitnessed(id) || history.IsAcknowledgedRemoval(id)) continue;
            if (acknowledgments.TryGetValue(id, out var candidates) &&
                candidates.FirstOrDefault(candidate => MatchesGitDeletion(model, git, deletion, candidate.Removal)) is { Checkpoint: { } checkpoint, Removal: { } removal })
            {
                string namedCommit = removal.Commit == deletion.Commit ? "" : $" The checkpoint names deleting commit {removal.Commit}.";
                findings.Info("history.deleted-in-git", deletion.Path, $"Deleted in commit {deletion.Commit}. Acknowledged by history checkpoint {checkpoint.Id} at {checkpoint.ComputedHash}.{namedCommit}");
            }
            else
                findings.Warning("history.deleted-in-git", deletion.Path, $"Deleted in commit {deletion.Commit}, which the checked-out commit reaches, and absent here. No history checkpoint witnessed it. Restore it from that commit's parent if it belongs here.");
        }

        return findings;
    }

    /// <inheritdoc />
    public RecordResponse? Record(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (!model.ById.TryGetValue(id, out RecordEnvelope? record) || !RunMcpCanRead(model, record))
            {
                return null;
            }

            if (McpWithholds(model, record) && !McpOwnWrite(model, record))
                throw new McpExposureRefusal(McpOutsideRecord(record));
            if (McpAccountPrivateRead(model, record) is { } exposure) throw new McpExposureRefusal(exposure);
            RecordFile? file = session.LoadedFile(record.ExpectedPath);
            using JsonDocument document = JsonDocument.Parse(file?.Bytes ?? []);
            return new RecordResponse(record.ExpectedPath, record.Id, record.Type, record.ComputedHash, ReportedCurrent(model, record), document.RootElement.Clone());
        }
    }

    /// <summary>
    /// Whether a record is current as the API reports it: a principal record only when it is the revision that describes its principal,
    /// read from the records their authors may write (EstateModel.Authority), so a client reading roles from it reads what the estate
    /// grants; any other record when it counts and no counting record supersedes it.
    /// </summary>
    private static bool ReportedCurrent(EstateModel model, RecordEnvelope record) =>
        record.Type == "principal" ? model.CurrentPrincipal(record.Id)?.Id == record.Id : model.IsCurrent(record);

    /// <summary>The current records of a type as the API reports them (<see cref="ReportedCurrent(EstateModel, RecordEnvelope)"/>).</summary>
    private static IEnumerable<RecordEnvelope> ReportedCurrent(EstateModel model, string type) => type == "principal"
        ? model.OfType("principal").Select(p => model.CurrentPrincipal(p.Id)).OfType<RecordEnvelope>().DistinctBy(p => p.Id)
        : model.Current(type);

    /// <inheritdoc />
    public IReadOnlyList<RecordResponse> Records(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        lock (gate)
        {
            EstateModel model = session.Load();
            var rows = new List<RecordResponse>();
            if (runMcpTicket.Value is string ticket && (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound
                || RunMcpBinding.BriefOnly(bound.Run))) return rows;
            // The release workspace consumes this projection. Scoped MCP reads keep the original record list and its visibility rules.
            bool releaseDestinations = type == "operation" && session.Manifest.RecordFormat >= 3 && !McpActive;
            ReleaseEditionAuthority? editions = releaseDestinations ? ReleaseEditionAuthority.Read(model) : null;
            ILookup<string, RecordEnvelope>? releases = releaseDestinations
                ? model.Current("release").ToLookup(r => EstateModel.BodyString(r, "version") ?? string.Empty, StringComparer.Ordinal)
                : null;
            foreach (RecordEnvelope record in ReportedCurrent(model, type).Where(record => McpCanServe(model, record)).OrderBy(r => r.Id, StringComparer.Ordinal))
            {
                using JsonDocument document = JsonDocument.Parse(session.LoadedFile(record.ExpectedPath)?.Bytes ?? []);
                rows.Add(new RecordResponse(record.ExpectedPath, record.Id, record.Type, record.ComputedHash, true, document.RootElement.Clone())
                {
                    ReleaseDestination = editions is not null && releases is not null && EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction
                        ? DescribeReleaseDestination(model, record, releases, editions) : null,
                });
            }

            return rows;
        }
    }

    private static ReleaseDestinationStatus DescribeReleaseDestination(EstateModel model, RecordEnvelope operation,
        ILookup<string, RecordEnvelope> releases, ReleaseEditionAuthority editions)
    {
        ReleaseDestinationBinding? binding = ReleaseDestinationBinding.FromOperation(operation);
        RecordEnvelope? release = binding is null ? null : releases[binding.Version].FirstOrDefault(r => binding.Matches(model, r));
        string? releaseStatus = release is null ? null : EstateModel.BodyString(release, "status");
        JsonElement target = PolicyRecords.Property(operation.Body, "target");
        ReleaseEditionAuthority.Edition? edition = editions.For(PolicyRecords.Text(target, "product"), PolicyRecords.Text(target, "version"));
        string? observation = releaseStatus == "published"
            ? $"Publication observed at {EstateModel.BodyString(release!, "url")}."
            : model.Chain(operation).Reverse().Select(id => model.ById[id]).Where(model.Counts)
                .Select(r => r.Body.TryGetProperty("observed", out JsonElement observed) && observed.ValueKind == JsonValueKind.Object
                    && observed.TryGetProperty("summary", out JsonElement summary) && summary.ValueKind == JsonValueKind.String ? summary.GetString() : null)
                .FirstOrDefault(summary => summary is not null);
        return new(binding?.Destination, release?.Id, releaseStatus, observation, edition?.State, edition?.ActiveVersion);
    }

    /// <inheritdoc />
    public WriteOutcome NewRecord(NewRecordRequest request) => NewRecordWith(request, [], submitted: false);

    // From 0.9.7 (FIX-201) a record that pins evidence the Runtime observed carries that evidence with it, so both are stored or neither is.
    private WriteOutcome NewRecordWith(NewRecordRequest request, ImmutableArray<byte[]> objects, bool submitted)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (SuppliesPairingEvidence(request.Type, request.Body)) return Refuse(PairingEvidenceOnly);
        if (RecordTypeRegistry.Find(request.Type) is null)
        {
            return Refuse($"Unknown record type '{request.Type}'.");
        }

        if (request.Type == RunStopRecord)
        {
            return Refuse("A reviewed run stop request must be prepared and signed by the person's device.");
        }

        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The authoring principal must be a ULID.");
        }

        RecordReference? subject = null;
        if (request.Subject is not null && !TryParseSubject(request.Subject, out subject))
        {
            return Refuse("The subject must be type:id or type:id:hash.");
        }

        DateTimeOffset? at = ParseAt(request.At);
        if (request.At is not null && at is null)
        {
            return Refuse("The authoring time must look like 2026-10-13T14:00:00Z.");
        }

        if (FutureTimeRefusal(at) is string future)
        {
            return Refuse(future);
        }

        if (request.Id is not null && !Ulid.IsValid(request.Id))
        {
            return Refuse("An explicit id must be a ULID.");
        }

        var draft = new RecordDraft(request.Type, request.By, request.Body, subject, request.Supersedes, at, request.Id) { Objects = objects, Submitted = submitted };
        if (request.Type == "history-checkpoint" && (request.At is not null || request.Id is not null))
        {
            return Refuse("A history checkpoint is written at the runtime's time with a fresh identity; it states no earlier time.");
        }

        // A principal or authority record gives roles and scopes read in time order, so it takes the runtime's fresh time and identity and
        // is judged against its author's authority now.
        if (request.Type is "principal" or "authority" && (request.At is not null || request.Id is not null))
        {
            return Refuse("Principal and authority records are written at the runtime's time with a fresh identity; they state no earlier time or chosen id.");
        }

        if (request.Type is "result" or "review")
        {
            lock (gate)
            {
                WriteOutcome evidence = NewEvidenceLocked(request, draft, session.Load());
                return request.Type == "result" ? WithResultNotices(evidence) : evidence;
            }
        }

        // From 0.9.4 (CODE-73), a new assignment's brief names its repository where it can be filled, and its overlaps are reported.
        if (request.Type == "assignment" && request.Body.ValueKind == JsonValueKind.Object && request.Body.TryGetProperty("brief", out JsonElement assigned))
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                RecordEnvelope? assignedOrder = subject is not null && model.ById.TryGetValue(subject.Id, out RecordEnvelope? pinned) && pinned.Type == "work-order" ? pinned : null;
                if (FillRepository(model, assigned, null, out _, assignedOrder) is JsonElement filled && filled.GetRawText() != assigned.GetRawText())
                {
                    JsonObject body = JsonNode.Parse(request.Body.GetRawText())!.AsObject();
                    body["brief"] = JsonNode.Parse(filled.GetRawText());
                    draft = draft with { Body = Element(body) };
                }

                return WithAssignmentNotices(WriteLocked(draft, model));
            }
        }

        if (request.Type == "attempt")
        {
            return WithAttemptNotices(Write(draft));
        }

        if (IsPolicyWrite(draft))
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                if (request.At is not null || request.Id is not null) return Refuse("Policy and duty evidence authoring uses the runtime's fresh time and record identity.");
                string? expected = request.Supersedes is { } prior ? model.ById.GetValueOrDefault(prior)?.ComputedHash
                    : request.Type == "policy-exception" ? subject?.Hash : Vericairn.Runtime.Policies.PolicyBasis.Hash(request.Body);
                if (expected is null || request.Expected != expected) return PolicyConflict();
                return SignedPolicyWrite(draft, model);
            }
        }

        if (draft.Type == "goal")
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                return WriteLocked(WithGoalInstanceNames(model, draft, request.FromRun), model);
            }
        }

        // From 0.9.3, a document revision written as a record, such as a summary-only correction, pins the bytes its file holds.
        if (request.Type == "document-revision" && DocumentRevisionContent(request.Body) is FindingList mismatch)
        {
            return WriteOutcome.Fail(new Problem("rejected", "Not written: the estate would be invalid with this record (1 error).", ToFindings(mismatch, "rejected").Findings));
        }

        return Write(draft);
    }

    /// <summary>
    /// A new document revision whose file is present in the estate with another hash or size than the body claims, or null. A file that
    /// is absent, or a body the record's own rules refuse, is left to those rules.
    /// </summary>
    private FindingList? DocumentRevisionContent(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || Text(body, "path") is not string path
            || Text(body, "hash") is not string claimed || !body.TryGetProperty("bytes", out JsonElement size) || !size.TryGetInt64(out long claimedBytes))
            return null;
        byte[] content;
        try
        {
            using FileStream? file = GeneratedDocumentVerification.TryOpenFile(session.Root, path, missingForDirectory: true);
            if (file is null) return null;
            content = EstateFiles.ReadAllBytes(file);
            if (Text(body, "hashMode") == RevisionLines.HashMode) content = RevisionLines.AuthoredContent(content);
        }
        catch (EstatePathRefusedException error)
        {
            var refused = new FindingList();
            refused.Error("document.pin-content", path, error.Message);
            return refused;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            content = [];
        }

        string actual = ContentHash.Sha256(content);
        if (actual == claimed && content.LongLength == claimedBytes) return null;
        var findings = new FindingList();
        findings.Error("document.pin-content", path, $"{path} holds {content.LongLength} bytes with hash {actual}, not the {claimedBytes} bytes and hash {claimed} this revision claims. A revision pins the exact bytes the file holds; read them again before writing it.");
        return findings;

        static string? Text(JsonElement body, string name) => body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <inheritdoc />
    public BriefResponse? Brief(string workOrder) => BriefFor(workOrder);

    /// <inheritdoc />
    public BriefResponse? BriefFor(string workOrder, string? recipient = null, string? assignment = null, CommunicationValues? view = null) =>
        ReadBrief(workOrder, true, null, recipient, assignment, view);

    /// <inheritdoc />
    public BriefResponse? BriefContext(string workOrder, long? maxBytes = null, string? recipient = null, string? assignment = null, CommunicationValues? view = null) =>
        ReadBrief(workOrder, false, maxBytes, recipient, assignment, view);

    private BriefResponse? ReadBrief(string workOrder, bool fullSelectedScope, long? maxBytes, string? recipient, string? assignment, CommunicationValues? view,
        IReadOnlyList<string>? searches = null, string? principal = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workOrder);
        lock (gate)
        {
            // One snapshot's model and the files it was judged from: a one-shot command's kept judgment, never a second one (FIX-148).
            (EstateModel model, IReadOnlyList<RecordFile> files) = session.LoadWithFiles();
            if (RequestDeviceRefusal(model) is not null)
            {
                return new BriefResponse(ContextDenied + "\n", Element(new JsonObject { ["completeness"] = ContextDenied }),
                    Problem: new Problem("denied", ContextDenied, []));
            }

            RecordEnvelope? order = WorkView.FindOrder(model, workOrder);
            if (order is null)
            {
                return null;
            }

            CommunicationProfile profile = Communication(recipient, assignment, view);
            if (assignment is not null && model.ById.TryGetValue(assignment, out RecordEnvelope? assigned) &&
                (WorkView.OrderOfAssignment(model, assigned) is not { } assignedOrder || !model.Chain(order).Contains(assignedOrder.Id, StringComparer.Ordinal)))
            {
                profile = profile with { Unavailable = "The selected assignment does not belong to this work brief; its communication override is not applied." };
            }

            return BriefLocked(model, files, order, fullSelectedScope: fullSelectedScope, maxBytes: maxBytes, profile: profile, searches: searches, principal: principal, assigned: assignment);
        }
    }

    /// <inheritdoc />
    public ObserveResponse? Observe(string workOrder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workOrder);
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? order = WorkView.FindOrder(model, workOrder);
            if (order is null)
            {
                return null;
            }

            RefuseMcpWorkView(model, order);
            model = McpReadView(model);
            JsonObject json = JsonNode.Parse(WorkView.RenderBriefJson(model, order))!.AsObject();
            List<RequestedProgress> progress = CurrentRequestedProgress(model, order);
            json["requestedProgress"] = JsonSerializer.SerializeToNode(progress, ProtocolJson.Options);
            return new ObserveResponse(WorkView.RenderObserve(model, order) + ProgressClaimPresentation.Render(progress), Element(json));
        }
    }

    /// <inheritdoc />
    public WriteOutcome Assign(AssignRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By) || !Ulid.IsValid(request.Contributor))
        {
            return Refuse("The assigning and contributing principals must be ULIDs.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? order = WorkView.FindOrder(model, request.WorkOrder);
            if (order is null)
            {
                return NotFound($"No current work order has key or id {request.WorkOrder}.");
            }

            var body = new JsonObject { ["contributor"] = request.Contributor, ["brief"] = JsonNode.Parse(request.Brief.GetRawText()) };
            if (request.Prompt is { } selected)
            {
                (JsonObject? use, Problem? problem) = PreparePrompt(model, request.By, selected, request.Contributor);
                if (problem is not null) return WriteOutcome.Fail(problem);
                body["promptUse"] = use;
            }
            if (request.Note is not null)
            {
                body["note"] = request.Note;
            }

            // From 0.9.4 (CODE-73), a brief with a path pattern names its repository: the brief's, the request's, or the estate's own.
            if (FillRepository(model, request.Brief, request.Repository, out string? unnamed, order) is not JsonElement filled)
            {
                return Refuse(unnamed!);
            }

            body["brief"] = JsonNode.Parse(filled.GetRawText());
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            return WithAssignmentNotices(WriteLocked(new RecordDraft("assignment", request.By, document.RootElement, order.Reference), model));
        }
    }

    /// <inheritdoc />
    public WriteOutcome Attempt(AttemptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The contributing principal must be a ULID.");
        }

        DateTimeOffset? at = ParseAt(request.At);
        if (request.At is not null && at is null)
        {
            return Refuse("The start time must look like 2026-10-13T14:00:00Z.");
        }

        if (FutureTimeRefusal(at) is string future)
        {
            return Refuse(future);
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? assignment = Latest(model, request.Assignment, "assignment");
            if (assignment is null)
            {
                return NotFound($"No assignment has id {request.Assignment}.");
            }

            // Under device signing both steps state the plan's time, so the record signed is the one written (MCP-03).
            at ??= DeviceSigningTime();
            var body = new JsonObject { ["startedAt"] = RecordParser.FormatTimestamp(at ?? DateTimeOffset.UtcNow), ["workspace"] = request.Workspace, ["note"] = request.Note };
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            return WithAttemptNotices(WriteLocked(new RecordDraft("attempt", request.By, document.RootElement, assignment.Reference, At: at), model));
        }
    }

    /// <inheritdoc />
    public WriteOutcome Result(ResultRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            JsonElement body = request.Body;
            if (body.ValueKind == JsonValueKind.Object && session.Manifest.RecordFormat >= 3)
            {
                if (body.TryGetProperty("progressClaim", out _)) return Refuse("progressClaim is retained by the runtime from the attempt's last claim.");
                if (Latest(model, request.Attempt, "attempt") is { } attempt && LatestProgressClaim(model, attempt) is { } claim)
                {
                    JsonObject retained = JsonNode.Parse(body.GetRawText())!.AsObject();
                    retained["progressClaim"] = ProgressExposure.Retain(claim);
                    body = Element(retained);
                }
            }
            return WithResultNotices(HasDuties(body) || request.Expected is not null
                ? SignedEvidenceAbout("result", "attempt", request.Attempt, request.By, body, request.Expected)
                : About("result", "attempt", request.Attempt, request.By, body));
        }
    }

    /// <inheritdoc />
    public WriteOutcome Amend(AmendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return About("amendment", "assignment", request.Assignment, request.By, request.Body);
    }

    /// <inheritdoc />
    public IReadOnlyList<DeviceRow> Devices()
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            IReadOnlyList<IDeviceKeyStore> stores = DeviceKeyStores.All();
            RunMcpBinding? binding = null;
            bool briefOnly = false;
            if (runMcpTicket.Value is string ticket)
            {
                if (RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket) is not { } bound) return [];
                binding = bound.Binding;
                briefOnly = RunMcpBinding.BriefOnly(bound.Run);
            }

            return model.Current("device").Where(record => !briefOnly || model.Chain(record)[0] == binding!.Device)
                .OrderBy(d => model.Chain(d)[0], StringComparer.Ordinal).Select(device =>
            {
                string identity = model.Chain(device)[0];
                RunMcpBinding? own = binding?.Device == identity ? binding : null;
                string principal = EstateModel.BodyString(device, "principal") ?? "?";
                string? purpose = EstateModel.BodyString(device, "purpose");
                bool visible = McpCanServe(model, device);
                bool sessionDevice = mcpRequest.Value is { Closed: false, Run: null } request
                    && principal == request.Principal && purpose != "run";
                if (!visible && own is null && !sessionDevice) return null;

                bool held = stores.Any(store => store.Has(identity));
                // Local stdio also needs its ordinary held device to choose write tools. This is the result of
                // the runtime's admission check, never a device record's prose or an alternative signing authority.
                bool writeControl = own is not null || sessionDevice && held && SignatureChecks.IsAdmitted(model, device);
                if (!visible)
                    return writeControl ? new DeviceRow(identity, principal, null, null, null, null,
                        "admitted", held, Purpose: purpose) : null;

                RecordEnvelope? admission = SignatureChecks.AdmissionOf(model, device);
                if (admission is not null && !McpCanServe(model, admission)) admission = null;
                return new DeviceRow(
                    identity,
                    principal,
                    model.CurrentPrincipal(principal) is RecordEnvelope p && McpCanServe(model, p) ? EstateModel.BodyString(p, "name") : null,
                    EstateModel.BodyString(device, "name"),
                    EstateModel.BodyString(device, "platform"),
                    EstateModel.BodyString(device, "custody"),
                    writeControl ? "admitted" : admission is null ? "not admitted" : EstateModel.BodyString(admission, "status") ?? "?",
                    held,
                    ReportedPresence(model, device),
                    purpose,
                    ProfilesOf(device))
                {
                    DevelopmentBuild = HasRecordedDevelopmentBuild(model, device) ? true : null,
                };
            }).OfType<DeviceRow>().ToList();
        }
    }

    // The marker describes the enrollment recorded by the admitting runtime. Signed evidence also identifies older enrollments
    // that predate the explicit marker, without applying today's enrollment policy or changing the key's standing.
    private static bool HasRecordedDevelopmentBuild(EstateModel model, RecordEnvelope device)
    {
        if (EstateModel.BodyString(device, "presenceVerification") != DeviceRecords.AndroidKeyAttestation) return false;
        RecordEnvelope initial = model.ById[model.Chain(device)[0]];
        bool marked = DeviceRecords.IsDevelopmentBuild(initial.Body);
        return EstateModel.BodyString(initial, "presenceVerification") == DeviceRecords.AndroidKeyAttestation
            && EstateModel.BodyString(device, "publicKey") == EstateModel.BodyString(initial, "publicKey")
            && marked == DeviceRecords.IsDevelopmentBuild(device.Body)
            && model.About(initial.Id, "admission").Any(admission => DevicePresence.TryRecordedAndroidEvidence(model, initial, admission, out JsonElement evidence)
                && marked == DeviceRecords.IsDevelopmentBuild(evidence)
                && (marked || evidence.TryGetProperty("signingDigests", out JsonElement digests) && digests.ValueKind == JsonValueKind.Array
                    && digests.EnumerateArray().Any(digest => digest.ValueKind == JsonValueKind.String
                        && digest.ValueEquals(AndroidAttestationApplication.DevelopmentSignerSha256))));
    }

    /// <inheritdoc />
    public WriteOutcome DeviceCreate(DeviceCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.Principal))
        {
            return Refuse("The principal must be a ULID.");
        }

        if (request.Profiles?.Contains("token", StringComparer.Ordinal) == true)
        {
            return Refuse("Token devices are made by an approved MCP authorization.");
        }

        lock (gate)
        {
            // Presence and the Secure Enclave are named in device records from record format 2: an older estate refuses them, and its
            // default custody is the strongest that format can name.
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return WriteOutcome.Fail(denied);
            }

            long format = model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat;
            RecordEnvelope? principal = model.CurrentPrincipal(request.Principal);
            string? kindOfPrincipal = principal is null ? null : EstateModel.BodyString(principal, "kind");
            bool person = kindOfPrincipal == "human";
            string purpose = request.Purpose ?? "signing";
            if (purpose is not ("signing" or "run") || purpose == "run" &&
                (format < 3 || kindOfPrincipal != "agent" || request.Profiles?.Any(profile => profile is not ("embedded" or "local-socket")) == true))
                return Refuse("Run devices require a format-3 estate and an agent principal, with embedded or local-socket profiles.");
            IDeviceKeyStore store;
            bool presence;
            try
            {
                // The strongest custody this machine offers unless the request names one. A person's device needs its owner's
                // presence wherever that custody enforces it; an agent's or a service's device signs unattended and never claims it.
                string kind = DeviceKeyStores.Named(request.Custody, enclave: format >= 2).Kind;
                presence = request.Presence ?? (format >= 2 && DeviceKeyStores.PresenceByDefault(person, kind));
                store = DeviceKeyStores.Named(kind, presence);
            }
            catch (Exception exception) when (exception is ArgumentException or PlatformNotSupportedException or EnclaveHelperMismatchException)
            {
                // The refusal is for a person: the message alone, without the parameter name an ArgumentException appends.
                string message = exception is ArgumentException { ParamName: { } name } ? exception.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal) : exception.Message;
                return Refuse(message);
            }

            if (presence && !person)
            {
                return Refuse("An agent's or a service's device signs unattended and never claims its owner's presence.");
            }

            if (format < 2 && (presence || store.Kind == SecureEnclaveCustody.Kind))
            {
                return Refuse("A device with presence or Secure Enclave custody is recorded in record format 2; upgrade the estate to a release that writes format 2 first.");
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            string id = Ulid.NewUlid(now).Value;
            byte[] publicKey;
            try
            {
                publicKey = store.Create(id);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                return Refuse(exception.Message);
            }

            IReadOnlyList<string> profiles = request.Profiles is { Count: > 0 } ? request.Profiles : ["embedded"];
            JsonObject body = DeviceRecords.Body(request.Principal, request.Name, VericairnHome.Platform(), store.Kind, RecordSigning.EncodePublicKey(publicKey), profiles, format, presence ? "required" : "none", purpose);
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            WriteOutcome outcome = WriteLocked(new RecordDraft("device", request.Principal, document.RootElement, At: now, Id: id), model, [new StoreSigner(store, id)]);
            if (!outcome.Ok)
            {
                store.Remove(id);
            }
            else
            {
                MachineDeviceInventory.Remember(id, person, presence, store.Kind);
            }

            return outcome;
        }
    }

    /// <inheritdoc />
    public WriteOutcome DeviceRename(DeviceRenameRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Refuse("A device is renamed to a descriptive name.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            if (Revisable(model, request.Device, out RecordEnvelope? device, out string? identity, out IDeviceKeyStore? store) is { } refusal)
            {
                return Refuse(refusal);
            }

            JsonObject body = RevisionBody(device!);
            body["name"] = request.Name;
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            return WriteLocked(new RecordDraft("device", EstateModel.BodyString(device!, "principal")!, document.RootElement, Supersedes: device!.Id), model, [new StoreSigner(store!, identity!)]);
        }
    }

    /// <inheritdoc />
    public WriteOutcome DeviceRotate(DeviceRotateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return WriteOutcome.Fail(denied);
            }

            if (Revisable(model, request.Device, out RecordEnvelope? device, out string? identity, out IDeviceKeyStore? current) is { } refusal)
            {
                return Refuse(refusal);
            }

            // The new key keeps the device's custody and presence unless the request names others; presence carries over only
            // where the new custody enforces it.
            IDeviceKeyStore next;
            bool presence;
            try
            {
                string custody = request.Custody ?? current!.Kind;
                presence = request.Presence ?? (EstateModel.BodyString(device!, "presence") == "required" && DeviceKeyStores.PresenceKinds.IndexOf(DeviceKeyStores.Named(custody).Kind) >= 0);
                next = DeviceKeyStores.Named(custody, presence);
            }
            catch (Exception exception) when (exception is ArgumentException or PlatformNotSupportedException or EnclaveHelperMismatchException)
            {
                return Refuse(exception is ArgumentException { ParamName: { } name } ? exception.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal) : exception.Message);
            }

            // The new key is made under the revision's id and signs beside the previous key; only once the revision is recorded
            // does it take the device's place, so a refused rotation leaves the device exactly as it was.
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string revision = Ulid.NewUlid(now).Value;
            byte[] publicKey;
            try
            {
                publicKey = next.Create(revision);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                return Refuse(exception.Message);
            }

            JsonObject body = RevisionBody(device!);
            body["publicKey"] = RecordSigning.EncodePublicKey(publicKey);
            body["custody"] = next.Kind;
            body["presence"] = presence ? "required" : "none";
            body.Remove("presenceVerification");
            body.Remove(DeviceRecords.DevelopmentBuildField);
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            WriteOutcome outcome = WriteLocked(new RecordDraft("device", EstateModel.BodyString(device!, "principal")!, document.RootElement, Supersedes: device!.Id, At: now, Id: revision), model, [new StoreSigner(current!, identity!), new StoreSigner(next, revision, identity!)]);
            if (!outcome.Ok)
            {
                next.Remove(revision);
                return outcome;
            }

            next.Promote(revision, identity!);
            if (current!.Kind != next.Kind)
            {
                current.Remove(identity!);
            }
            bool person = model.CurrentPrincipal(EstateModel.BodyString(device!, "principal")!) is { } owner
                && EstateModel.BodyString(owner, "kind") == "human";
            MachineDeviceInventory.Remember(identity!, person, presence, next.Kind);

            return outcome;
        }
    }

    /// <summary>A device can be revised here when the estate is at record format 2, the device exists, and this machine holds its key.</summary>
    private string? Revisable(EstateModel model, string deviceId, out RecordEnvelope? device, out string? identity, out IDeviceKeyStore? store)
    {
        store = null;
        identity = null;
        device = Latest(model, deviceId, "device");
        if ((model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat) < 2)
        {
            return "A device keeps its identity across a rename or a rotation from record format 2; upgrade the estate to a release that writes format 2 first.";
        }

        if (device is null)
        {
            return $"No device {deviceId} in this estate.";
        }

        string id = model.Chain(device)[0];
        identity = id;
        store = DeviceKeyStores.All().FirstOrDefault(s => s.Has(id));
        return store is null ? $"This machine holds no key for device {id}; a device is renamed or rotated where its key is held." : null;
    }

    /// <summary>The body of a device's next revision: its current body, with the fields record format 2 requires.</summary>
    private static JsonObject RevisionBody(RecordEnvelope device)
    {
        JsonObject body = JsonNode.Parse(device.Body.GetRawText())!.AsObject();
        body["presence"] ??= "none";
        body["purpose"] ??= "signing";
        return body;
    }

    /// <inheritdoc />
    public WriteOutcome DeviceAdmit(AdmitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The admitting principal must be a ULID.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? device = Latest(model, request.Device, "device");
            if (device is null)
            {
                return NotFound($"No device has id {request.Device}.");
            }

            var body = new JsonObject { ["principal"] = EstateModel.BodyString(device, "principal"), ["status"] = "admitted", ["note"] = request.Note };
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            var draft = new RecordDraft("admission", request.By, document.RootElement, device.Reference);
            return request.Recovery is null ? WriteLocked(draft, model) : WriteWithRecovery(draft, model, request.Recovery, request.Passphrase);
        }
    }

    /// <summary>Raised after this runtime records a successful revocation, so its relay can close a device's streams.</summary>
    internal event Action<string>? DeviceAdmissionRevoked;

    /// <inheritdoc />
    public WriteOutcome DeviceRevoke(RevokeRequest request) => DeviceRevoke(request, null);

    // A supplied clock reading lets journeys exercise the whole-second boundary deterministically.
    internal WriteOutcome DeviceRevoke(RevokeRequest request, DateTimeOffset? at)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The revoking principal must be a ULID.");
        }

        WriteOutcome outcome;
        lock (gate)
        {
            // Other runtimes can also write this estate. Choose the signature cutoff and record the revocation under their shared lock.
            outcome = UnderWriteLock(() =>
            {
                EstateModel model = session.Load();
                RecordEnvelope? device = Latest(model, request.Device, "device");
                if (device is null)
                {
                    return NotFound($"No device has id {request.Device}.");
                }

                RecordEnvelope? admission = SignatureChecks.AdmissionOf(model, device);
                if (admission is null || EstateModel.BodyString(admission, "status") != "admitted")
                {
                    return Refuse($"Device {request.Device} has no current admission to revoke.");
                }

                DateTimeOffset now = at ?? DateTimeOffset.UtcNow;
                string revokedAt = RecordParser.FormatTimestamp(now);
                if (string.CompareOrdinal(revokedAt, admission.At) < 0) revokedAt = admission.At;
                var deviceRevisions = model.Chain(device).ToHashSet(StringComparer.Ordinal);
                // Only a record dated within the authoring tolerance of this clock can move the cutoff: no runtime writes one later,
                // so a record placed with a later date stays after the revocation and its signature does not count.
                DateTimeOffset latest = now + global::Vericairn.Records.History.SignedHistory.ClockTolerance;
                RecordEnvelope? lastSigned = model.CountingRecords
                    .Where(record => string.CompareOrdinal(record.At, revokedAt) >= 0 && record.AtTime <= latest &&
                        record.Signatures.Any(signature => deviceRevisions.Contains(signature.Device)) && SignatureChecks.IsAuthentic(model, record))
                    .MaxBy(record => record.At, StringComparer.Ordinal);
                if (lastSigned is not null)
                {
                    // A timestamp has whole-second precision and the signature cutoff is inclusive. Current standing is withdrawn
                    // as soon as the revocation is recorded, independently of this cutoff for checking historical signatures.
                    if (lastSigned.AtTime > DateTimeOffset.MaxValue.AddSeconds(-1))
                        return Refuse("The device signed a record at the last representable second. A later signature cutoff cannot be recorded.");
                    revokedAt = RecordParser.FormatTimestamp(lastSigned.AtTime.AddSeconds(1));
                }

                var body = new JsonObject { ["principal"] = EstateModel.BodyString(device, "principal"), ["status"] = "revoked", ["note"] = request.Reason, ["revokedAt"] = revokedAt };
                using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
                var draft = new RecordDraft("admission", request.By, document.RootElement, device.Reference, admission.Id, At: now);
                return request.Recovery is null ? WriteLocked(draft, model) : WriteWithRecovery(draft, model, request.Recovery, request.Passphrase);
            }, WriteOutcome.Fail);
            if (outcome.Written is not null) outcome = outcome with { RevocationReach = [ObserveRevocation("written")] };
        }

        if (outcome.Ok)
        {
            DeviceAdmissionRevoked?.Invoke(request.Device);
        }

        return outcome;
    }

    /// <inheritdoc />
    public WriteOutcome DeviceRecovery(DeviceRecoveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.Principal))
        {
            return Refuse("The principal must be a ULID.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Refuse("A recovery device has a descriptive name.");
        }

        if (request.Passphrase is null || request.Passphrase.Length < RecoveryKey.MinimumPassphrase)
        {
            return Refuse($"A recovery key is encrypted with a passphrase of at least {RecoveryKey.MinimumPassphrase} characters.");
        }

        // The key file never enters the estate's repository, where a commit would publish it.
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.Root)) + Path.DirectorySeparatorChar;
        if (string.IsNullOrWhiteSpace(request.Output) || !Path.IsPathFullyQualified(request.Output) || Path.GetFullPath(request.Output).StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            return Refuse("A recovery key is written to an absolute path the operator names, outside the estate's repository.");
        }

        if (File.Exists(request.Output) || Directory.Exists(request.Output))
        {
            return Refuse($"{request.Output} exists, and a recovery key never overwrites anything.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return WriteOutcome.Fail(denied);
            }

            if ((model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat) < 2)
            {
                return Refuse("A recovery device is recorded in record format 2; upgrade the estate to a release that writes format 2 first.");
            }

            if (!model.HasRole(request.Principal, Roles.Operator))
            {
                return Refuse("A recovery device belongs to an operator.");
            }

            // An admitted device of the operator held here admits the recovery device, so nothing is made without one.
            IReadOnlyList<IDeviceKeyStore> stores = DeviceKeyStores.All();
            if (!model.Current("device").Any(d => EstateModel.BodyString(d, "principal") == request.Principal && SignatureChecks.IsAdmitted(model, d) && stores.Any(s => s.Has(model.Chain(d)[0]))))
            {
                return Refuse("A recovery device is made on a machine that holds an admitted device of the operator, which admits it.");
            }

            // The key exists in memory and in the encrypted file only; no key store ever holds it.
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string id = Ulid.NewUlid(now).Value;
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            try
            {
                RecoveryKey.Write(request.Output, key, request.Passphrase, id, EstateModel.BodyString(model.CurrentEstate!, "slug") ?? "?");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Refuse(exception.Message);
            }

            var body = new JsonObject
            {
                ["principal"] = request.Principal,
                ["name"] = request.Name,
                ["platform"] = VericairnHome.Platform(),
                ["custody"] = DeviceKeyStores.OfflineKind,
                ["algorithm"] = RecordSigning.Algorithm,
                ["publicKey"] = RecordSigning.EncodePublicKey(key.ExportSubjectPublicKeyInfo()),
                ["profiles"] = new JsonArray("embedded"),
                ["presence"] = "none",
                ["purpose"] = "recovery",
            };
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            WriteOutcome device = WriteLocked(new RecordDraft("device", request.Principal, document.RootElement, At: now, Id: id), model, [new KeySigner(key, id)]);
            if (!device.Ok)
            {
                File.Delete(request.Output);
                return device;
            }

            var admission = new JsonObject { ["principal"] = request.Principal, ["status"] = "admitted", ["note"] = "The operator's recovery device; its key is kept offline." };
            using JsonDocument admissionDocument = JsonDocument.Parse(admission.ToJsonString());
            WriteOutcome admitted = WriteLocked(new RecordDraft("admission", request.Principal, admissionDocument.RootElement, new RecordReference("device", id, device.Written!.Hash)), session.Load());
            return admitted.Ok ? device : WriteOutcome.Fail(new Problem("refused", $"Recovery device {id} is recorded, but its admission was refused: {admitted.Problem?.Message} Its key is at {request.Output}; admit it with vericairn devices admit.", admitted.Problem?.Findings ?? []));
        }
    }

    /// <summary>Writes a record signed by the operator's recovery device, its key opened in memory from its file with its passphrase.</summary>
    private WriteOutcome WriteWithRecovery(RecordDraft draft, EstateModel model, string path, string? passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            return Refuse("A recovery key opens with its passphrase.");
        }

        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            return Refuse($"No recovery key at {path}.");
        }

        ECDsa key;
        try
        {
            key = RecoveryKey.Open(path, passphrase);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return Refuse($"The recovery key at {path} does not open with this passphrase, or the file holds no recovery key.");
        }

        using (key)
        {
            string publicKey = RecordSigning.EncodePublicKey(key.ExportSubjectPublicKeyInfo());
            RecordEnvelope? device = model.Current("device").FirstOrDefault(d => EstateModel.BodyString(d, "publicKey") == publicKey && EstateModel.BodyString(d, "purpose") == "recovery");
            if (device is null || EstateModel.BodyString(device, "principal") != draft.By || !SignatureChecks.IsAdmitted(model, device))
            {
                return Refuse($"The key at {path} is not the key of an admitted recovery device of {draft.By}.");
            }

            return WriteLocked(draft, model, [new KeySigner(key, model.Chain(device)[0])]);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DocumentRow> Documents()
    {
        lock (gate)
        {
            EstateModel model = McpReadView(session.Load());
            return LivingDocuments.Derive(model).Select(d => new DocumentRow(
                d.Path,
                d.Repository,
                d.Declaration.Id,
                EstateModel.BodyString(d.Declaration, "title"),
                d.Unavailable.Count > 0 ? "unavailable" : d.Due ? "due" : "current",
                d.Level,
                d.Reasons.Select(r => new DocumentReason(r.On, r.Level, r.Summary, r.Record)).ToList(),
                d.Clearance?.Id,
                d.Unavailable,
                d.Notes)).ToList();
        }
    }

    /// <inheritdoc />
    public WriteOutcome DocumentReview(string declaration, DocumentReviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The reviewing principal must be a ULID.");
        }

        if (DocumentReviewType.Outcomes.IndexOf(request.Outcome) < 0)
        {
            return Refuse($"A document review's outcome is {string.Join(", ", DocumentReviewType.Outcomes)}.");
        }

        if (request.Independence is not null && DocumentReviewType.Independences.IndexOf(request.Independence) < 0)
        {
            return Refuse($"A document review's independence is {string.Join(", ", DocumentReviewType.Independences)}.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? declared = Latest(model, declaration, "living-document");
            if (declared is null)
            {
                return NotFound($"No living-document declaration has id {declaration}.");
            }
            if (GeneratedDocumentContract.IsStrict(model, declared))
                return Refuse("Wholly generated documents are proved by their sources and cannot receive authored clearance.");
            if (request.Sections?.Any(s => s is null || s.Judgments?.Any(j => j is null || j.Evidence is null) == true) == true)
                return Refuse("Section reviews and their judgments must contain complete objects and evidence arrays.");

            // Who wrote an estate file is in the estate's own revisions, and they decide its reviewer's independence. Who wrote a
            // document of another repository is not in the estate, so there the reviewer states it; without a statement a
            // principal with the builder role, which writes the product's documents, is taken to review its own work.
            string independence = DocumentIndependence(model, declared, request.By, request.Outcome);
            if (request.Sections is { Count: > 0 } sectionRequests)
            {
                IReadOnlyList<global::Vericairn.Records.Templates.TemplateSectionState> sectionStates = global::Vericairn.Records.Templates.TemplateDocuments.Sections(model, declared, request.Commit);
                bool self = request.Outcome == "revised" || sectionRequests.Any(r => r.Outcome == "revised"
                    || sectionStates.Any(s => s.Id == r.Id && s.Writer == request.By));
                independence = self ? "self" : model.HasRole(request.By, Roles.Operator) ? "operator" : "independent-agent";
            }
            if (EstateModel.BodyString(declared, "repository") is not null)
            {
                independence = request.Independence ?? (model.HasRole(request.By, Roles.Builder) ? "self" : independence);
            }
            else if (request.Independence is not null && request.Independence != independence)
            {
                return Refuse($"{EstateModel.BodyString(declared, "path")} is an estate file, whose revisions in the estate decide its reviewer's independence: {independence} for this review, not {request.Independence}.");
            }

            // The runtime, not the reviewer, states what was reviewed: the exact bytes (of the estate's file, or of another
            // repository's at a commit through its source), the covered paths' identity and the triggers the review answers; and it
            // runs the declared checks, so a failed one refuses the clearance before anything is written.
            string path = EstateModel.BodyString(declared, "path")!;
            byte[] bytes;
            string? commit = null;
            string? covered = null;
            Func<string, bool>? exists = null;
            IReadOnlyList<string> coveredPaths = LivingDocuments.CoveredTriggerPaths(declared);
            if (EstateModel.BodyString(declared, "repository") is null)
            {
                if (EstateFiles.TryReadAllBytes(session.Root, path) is not byte[] held)
                    return Refuse($"{path} is not in the estate's working tree; a review reads the document it clears.");

                bytes = held;
                covered = coveredPaths.Count > 0 ? LivingDocuments.CoveredIdentity(session.Root, coveredPaths) : null;
            }
            else
            {
                string sourceName = EstateModel.BodyString(declared, "source") ?? "?";
                if (request.Commit is null)
                {
                    return Refuse($"{path} is in another repository and is reviewed at a commit; name the commit.");
                }

                if (DocumentSources.Find(sourceName) is not IDocumentSource source)
                {
                    return Refuse($"{path} is read through {sourceName}, which no installed pack provides here.");
                }

                if (source.Resolve(model, declared, request.Commit) is not string resolved)
                {
                    return Refuse($"No clone of {path}'s repository with commit {request.Commit} is registered on this machine; register one with vericairn sources clone.");
                }

                if (source.Read(model, declared, resolved) is not byte[] read)
                {
                    return Refuse($"{path} is not in its repository at {resolved[..12]}.");
                }

                bytes = read;
                commit = resolved;
                exists = relative => source.Exists(model, declared, resolved, relative);
                covered = coveredPaths.Count > 0 ? source.Covered(model, declared, coveredPaths, resolved) : null;
            }

            string text = System.Text.Encoding.UTF8.GetString(bytes);
            LivingDocuments.State state = LivingDocuments.Derive(model).First(d => d.Declaration.Id == declared.Id);
            List<RecordEnvelope> answered = state.Reasons.Where(r => r.Record is not null).Select(r => model.ById[r.Record!]).ToList();
            IReadOnlyList<DocumentChecks.Outcome> checks = DocumentChecks.Run(model, declared, text, path, commit is null ? session.Root : null, answered, exists, commit);
            var content = new JsonObject { ["hash"] = ContentHash.Sha256(bytes), ["bytes"] = bytes.Length };
            if (commit is not null)
            {
                content["commit"] = commit;
            }

            var body = new JsonObject
            {
                ["outcome"] = request.Outcome,
                ["content"] = content,
                ["answers"] = new JsonArray(state.Reasons.Select(r => (JsonNode)(r.Record is null
                    ? new JsonObject { ["on"] = r.On }
                    : new JsonObject { ["on"] = r.On, ["record"] = new JsonObject { ["type"] = model.ById[r.Record].Type, ["id"] = r.Record, ["hash"] = model.ById[r.Record].ComputedHash } })).ToArray()),
                ["independence"] = independence,
                ["summary"] = request.Summary,
                ["findings"] = new JsonArray((request.Findings ?? []).Select(f => (JsonNode)(f.Location is null
                    ? new JsonObject { ["severity"] = f.Severity, ["summary"] = f.Summary }
                    : new JsonObject { ["severity"] = f.Severity, ["summary"] = f.Summary, ["location"] = f.Location })).ToArray()),
                ["checks"] = new JsonArray(checks.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["outcome"] = c.Result, ["summary"] = c.Summary }).ToArray()),
            };
            if (covered is not null)
            {
                body["covered"] = covered;
            }

            if (request.Sections is not null)
            {
                try { body["sections"] = global::Vericairn.Records.Templates.TemplateDocuments.ReviewSections(model, declared, text, commit, request.By, request.Sections.Select(SectionRequest).ToArray()); }
                catch (InvalidOperationException error) { return Refuse(error.Message); }
            }
            else if (global::Vericairn.Records.Templates.TemplateCatalog.Pin(declared) is not null)
                return Refuse("A template instance is reviewed section by section; name the sections and fidelity being reviewed.");

            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            WriteOutcome outcome = WriteLocked(new RecordDraft("document-review", request.By, document.RootElement, declared.Reference), model);
            // A refusal for a failed check carries what each failed check found as child findings of that one error: for links-resolve, every link
            // that does not resolve, at the document's repository-relative path with its line and column (FIX-122).
            if (outcome.Problem is { } refusal && refusal.Findings.Any(f => f.Code == "document.check-failed"))
            {
                FindingDto[] details = [.. checks.Where(c => c.Result == "failed").SelectMany(c => c.Details.Count > 0
                    ? c.Details.Select(d => new FindingDto("info", "document.check-detail", d.Location, d.Message))
                    : [new FindingDto("info", "document.check-detail", path, c.Name + ": " + c.Summary)])];
                outcome = outcome with { Problem = refusal with { Findings = [.. refusal.Findings, .. details] } };
            }

            return outcome;
        }
    }

    /// <inheritdoc />
    public AsksResponse Asks(string? principal = null)
    {
        lock (gate)
        {
            EstateModel judged = session.Load();
            EstateModel model = McpReadView(judged);
            using JsonDocument json = JsonDocument.Parse(global::Vericairn.Records.Estate.Asks.RenderJson(model, principal));
            // A device's cursor is its own principal's; on the local socket the user reads for the principal asked, when one is.
            return new AsksResponse(global::Vericairn.Records.Estate.Asks.RenderText(model, principal), json.RootElement.Clone())
            {
                EventsCursor = EventsCursorLocked(judged, RequestPrincipal(judged) ?? (judged.CurrentPrincipal(principal) is null ? null : principal), new EventPass { Asks = true }),
            };
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<GoalRow> Goals()
    {
        lock (gate)
        {
            EstateModel model = McpReadView(session.Load());
            return GoalView.Rows(model)
                .Select(r => new GoalRow(r.Id, r.Hash, r.Title, r.Status, r.Sponsor, r.SponsorName)).ToList();
        }
    }

    /// <inheritdoc />
    public GoalResponse? Goal(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (gate)
        {
            EstateModel judged = session.Load();
            RecordEnvelope? goal = GoalView.Find(judged, id);
            if (goal is null)
            {
                return null;
            }

            RefuseMcpView(judged, [goal]);
            EstateModel model = McpReadView(judged);
            DateTimeOffset now = FlowClock.GetUtcNow();
            using JsonDocument json = JsonDocument.Parse(GoalView.RenderJson(model, goal, now));
            return new GoalResponse(GoalView.RenderText(model, goal, now), json.RootElement.Clone())
            {
                EventsCursor = EventsCursorLocked(judged, null, new EventPass { StepsOfGoal = judged.Chain(goal)[0] }),
                ActiveStatusHash = json.RootElement.GetProperty("status").GetString() == "active" ? ActiveGoalStatusHash(model, goal) : null,
            };
        }
    }

    private static string? ActiveGoalStatusHash(EstateModel model, RecordEnvelope goal)
    {
        IReadOnlyList<RecordEnvelope> statuses = GoalRules.Statuses(model, goal);
        return statuses.Count == 0 ? null : statuses[^1].ComputedHash;
    }

    /// <inheritdoc />
    public WriteOutcome GoalPropose(GoalProposeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Load();
            (RecordDraft? draft, Problem? problem) = GoalProposalDraft(model, request);
            return draft is null ? WriteOutcome.Fail(problem!) : WriteLocked(draft, model);
        }
    }

    private (RecordDraft? Draft, Problem? Problem) GoalProposalDraft(EstateModel model, GoalProposeRequest request)
    {
        if (!Ulid.IsValid(request.By))
        {
            return (null, Refuse("The proposing principal must be a ULID.").Problem);
        }

        RecordEnvelope? previous = request.Supersedes is null ? null : GoalView.Find(model, request.Supersedes);
        if (request.Supersedes is not null && (previous is null || previous.Id != request.Supersedes))
        {
            return (null, previous is null
                ? NotFound($"No goal has id {request.Supersedes}.").Problem
                : Refuse($"Goal {request.Supersedes} was revised by {previous.Id}; a revision supersedes the current one.").Problem);
        }

        IReadOnlyList<(string Code, string Message)> refusals = previous is null ? [] : GoalRules.RevisionRefusals(model, previous, request.By);
        if (refusals.Count > 0)
        {
            return (null, Refuse(string.Join(" ", refusals.Select(r => r.Message))).Problem);
        }

        JsonElement body = request.Body;
        JsonElement plan = TJson.Object(body, "plan");
        if (TJson.Object(plan, "flow").ValueKind == JsonValueKind.Object || TJson.Object(plan, "standing").ValueKind == JsonValueKind.Object)
        {
            string id = Ulid.NewUlid().Value;
            string at = RecordParser.FormatTimestamp(FlowClock.GetUtcNow());
            long format = model.Manifest?.RecordFormat ?? RecordFormats.Current;
            RecordEnvelope Candidate(JsonElement value) =>
                new("goal", id, at, request.By, null, request.Supersedes, value, string.Empty, string.Empty, [], format);

            body = GoalInstanceNames(model, Candidate(body), request.FromRun);
            if (FlowPathRefusal(model, Candidate(body)) is Problem paths)
            {
                return (null, paths);
            }
        }

        return (new RecordDraft("goal", request.By, body, null, request.Supersedes), null);
    }

    /// <inheritdoc />
    public WriteOutcome GoalActivate(string goal, GoalActionRequest request) => GoalTransition(goal, request, "activate");

    /// <inheritdoc />
    public WriteOutcome GoalPause(string goal, GoalActionRequest request) => GoalTransition(goal, request, "pause");

    /// <inheritdoc />
    public WriteOutcome GoalResume(string goal, GoalActionRequest request) => GoalTransition(goal, request, "resume");

    /// <inheritdoc />
    public WriteOutcome GoalStop(string goal, GoalActionRequest request) => GoalTransition(goal, request, "stop");

    /// <inheritdoc />
    public WriteOutcome GoalEvaluate(string goal, GoalEvaluateRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The evaluating principal must be a ULID.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return NotFound($"No goal has id {goal}.");
            }

            // The evaluator did none of the work: refused before anything is written, as the record's rule would refuse it.
            if (GoalRules.StepAuthors(model, current).Contains(request.By))
            {
                return Refuse($"A goal is evaluated by a principal other than any step's author, and {request.By} authored one of the steps of goal {current.Id}.");
            }

            List<JsonElement> completion = current.Body.TryGetProperty("completion", out JsonElement c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [];
            var given = new Dictionary<int, GoalVerdict>();
            var problems = new List<string>();
            foreach (GoalVerdict verdict in request.Verdicts ?? [])
            {
                if (verdict.Condition < 1 || verdict.Condition > completion.Count)
                {
                    problems.Add($"The goal has conditions 1 to {completion.Count}, not {verdict.Condition}.");
                }
                else if (GoalRules.EvaluationVerdicts.IndexOf(verdict.Verdict) < 0)
                {
                    problems.Add($"Condition {verdict.Condition}'s verdict is one of {string.Join(", ", GoalRules.EvaluationVerdicts)}, not '{verdict.Verdict}'.");
                }
                else if (!given.TryAdd(verdict.Condition, verdict))
                {
                    problems.Add($"Condition {verdict.Condition} has more than one verdict.");
                }
            }

            var conditions = new JsonArray();
            var verdicts = new List<string>();
            foreach ((JsonElement condition, int index) in completion.Select((e, i) => (e, i)))
            {
                int number = index + 1;
                given.TryGetValue(number, out GoalVerdict? judged);
                List<RecordReference> read = [];
                foreach (string id in judged?.Read ?? [])
                {
                    if (model.ById.TryGetValue(id, out RecordEnvelope? record))
                    {
                        read.Add(record.Reference);
                    }
                    else
                    {
                        problems.Add($"Condition {number} names {id} among the records read, and no record has that id.");
                    }
                }

                string verdictValue;
                string reason;
                if (condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("record", out _))
                {
                    // A record predicate is the runtime's to decide; the evaluator may only judge one that is not met impossible.
                    GoalPredicates.Verdict runtime = GoalPredicates.Evaluate(model, condition);
                    if (judged is not null && judged.Verdict != "impossible" && judged.Verdict != (runtime.Value == "met" ? "met" : "not-yet"))
                    {
                        problems.Add($"Condition {number} is a record predicate, which the runtime finds {runtime.Value}: {runtime.Reason}");
                    }
                    else if (judged?.Verdict == "impossible" && runtime.Value == "met")
                    {
                        problems.Add($"Condition {number} is a record predicate the runtime finds met; it is not impossible.");
                    }

                    verdictValue = judged?.Verdict == "impossible" ? "impossible" : runtime.Value == "met" ? "met" : "not-yet";
                    reason = judged?.Reason is { Length: > 0 } own ? $"{own} The runtime: {runtime.Reason}" : runtime.Reason;
                    read = [.. runtime.Read, .. read.Where(r => runtime.Read.All(k => k.Id != r.Id))];
                }
                else if (judged is null)
                {
                    problems.Add($"Condition {number} is an evidence statement; the evaluator gives its verdict: met, not-yet or impossible.");
                    continue;
                }
                else
                {
                    if (judged.Verdict == "met" && read.Count == 0)
                    {
                        problems.Add($"Condition {number} is an evidence statement found met; name the records read.");
                    }

                    verdictValue = judged.Verdict;
                    reason = string.IsNullOrWhiteSpace(judged.Reason) ? "No reason given." : judged.Reason;
                }

                verdicts.Add(verdictValue);
                conditions.Add(new JsonObject
                {
                    ["verdict"] = verdictValue,
                    ["reason"] = reason.Length > 4000 ? reason[..3999] + "…" : reason,
                    ["read"] = new JsonArray(read.Select(r => (JsonNode)new JsonObject { ["type"] = r.Type, ["id"] = r.Id, ["hash"] = r.Hash }).ToArray()),
                });
            }

            if (problems.Count > 0)
            {
                return Refuse("Not evaluated: " + string.Join(" ", problems));
            }

            string independence = current.By == request.By ? "self" : model.HasRole(request.By, Roles.Operator) ? "operator" : "independent-agent";
            var body = new JsonObject
            {
                ["independence"] = independence,
                ["outcome"] = verdicts.All(v => v == "met") ? "pass" : verdicts.Contains("impossible") ? "fail" : "findings",
                ["summary"] = request.Summary,
                ["findings"] = new JsonArray(),
                ["conditions"] = conditions,
            };
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            return WriteLocked(new RecordDraft("review", request.By, document.RootElement, current.Reference), model);
        }
    }

    /// <inheritdoc />
    public WriteOutcome GoalAccept(string goal, GoalAcceptRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The accepting principal must be a ULID.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return NotFound($"No goal has id {goal}.");
            }

            if (GoalRules.Achievement(model, current) is RecordEnvelope achieved)
            {
                return Refuse($"Goal {current.Id} was achieved by acceptance {achieved.Id}; a new objective is a new goal.");
            }

            // Every rule the acceptance record keeps, and every record predicate holding now, refused all at once before anything is written.
            RecordEnvelope? evaluation = GoalRules.CurrentEvaluation(model, current);
            var refusals = GoalRules.AcceptanceRefusals(model, current, request.By, evaluation is null ? [] : [evaluation.Id]).Select(r => r.Message).ToList();
            List<JsonElement> completion = current.Body.TryGetProperty("completion", out JsonElement c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [];
            foreach ((JsonElement condition, int index) in completion.Select((e, i) => (e, i)).Where(x => x.e.ValueKind == JsonValueKind.Object && x.e.TryGetProperty("record", out _)))
            {
                GoalPredicates.Verdict now = GoalPredicates.Evaluate(model, condition);
                if (now.Value != "met")
                {
                    refusals.Add($"Condition {index + 1} is {now.Value} now: {now.Reason}");
                }
            }

            // From 0.9.4 (FIX-143) a reason closes the run with the acceptance: each unsettled step recorded with its reason, judged with it.
            RunClosings.Plan? closing = request.Reason is null && request.StepReasons is not { Count: > 0 } ? null
                : RunClosings.Prepare(model, current, request.By, request.Reason, StepReasons(request.StepReasons), DateTimeOffset.UtcNow);
            refusals.AddRange(closing?.Refusals ?? []);
            if (refusals.Count > 0)
            {
                return Refuse("Not accepted: " + string.Join(" ", refusals));
            }

            var body = new JsonObject { ["statement"] = request.Statement, ["basis"] = new JsonArray(evaluation!.Id), ["self"] = current.By == request.By };
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            var accepting = new RecordDraft("acceptance", request.By, document.RootElement, current.Reference);
            if (closing is null)
            {
                return WriteLocked(accepting, model);
            }

            if (LocalRecordPresenceRefusal(model, accepting) is Problem presenceRequired) return WriteOutcome.Fail(presenceRequired);

            // The closing and the acceptance are judged together and stored as one batch, both announced before the first presence prompt.
            var closingDraft = new RecordDraft("goal-status", request.By, JsonSerializer.SerializeToElement(closing.Body()), current.Reference);
            using IDisposable counted = presence.Action("goal accept " + current.Id,
                new[] { closingDraft, accepting }.Where(draft => SignsWithPresence(model, draft)).Select(draft => DescribeRecord(draft, model)));
            (AuthoredRecord? closed, Problem? refusal) = AuthorLocked(closingDraft, model);
            if (closed is null)
            {
                return WriteOutcome.Fail(refusal!);
            }

            (AuthoredRecord? accepted, refusal) = AuthorLocked(accepting, model);
            if (accepted is null)
            {
                return WriteOutcome.Fail(refusal!);
            }

            (IReadOnlyList<RecordWritten> written, Problem? problem) = StoreTogetherLocked([closed, accepted], "Close a goal's run with its unsettled steps and accept the goal.", null);
            RecordWritten? acceptance = written.FirstOrDefault(w => w.Id == accepted.Envelope.Id);
            return problem is null ? WriteOutcome.Success(acceptance!) : new WriteOutcome(written.Count == 0 ? null : written[^1], problem);
        }
    }

    /// <inheritdoc />
    public WriteOutcome GoalClose(string goal, GoalCloseRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The closing principal must be a ULID.");
        }

        if (request.Reason is null && request.StepReasons is not { Count: > 0 })
        {
            return Refuse("A run is closed with a reason: one for every unsettled step, or one for each of them.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return NotFound($"No goal has id {goal}.");
            }

            // Who decides for the goal, a person, closes its run: every refusal at once, before anything is written (FIX-143).
            RunClosings.Plan closing = RunClosings.Prepare(model, current, request.By, request.Reason, StepReasons(request.StepReasons), DateTimeOffset.UtcNow);
            if (closing.Refusals.Count > 0)
            {
                return Refuse("Not closed: " + string.Join(" ", closing.Refusals));
            }

            return WriteLocked(new RecordDraft("goal-status", request.By, JsonSerializer.SerializeToElement(closing.Body()), current.Reference), model);
        }
    }

    /// <summary>The reasons a request gives single steps, as step and reason.</summary>
    private static List<(string Step, string Reason)> StepReasons(IReadOnlyList<GoalStepReason>? reasons) =>
        [.. (reasons ?? []).Select(r => (r.Step ?? string.Empty, r.Reason ?? string.Empty))];

    /// <summary>
    /// Records a goal's next status: activate a proposed goal; pause an active one; resume a paused, budget-limited or blocked one;
    /// stop one that has not ended, a goal whose run was closed among them, which is otherwise neither activated, paused nor resumed.
    /// Activation and resumption are its sponsor's, a person within the authority to spend, or an
    /// operator's for a goal an agent sponsors; pausing and stopping are the sponsor's or that operator's. Follow-on refusals
    /// accompany the recorded transition.
    /// </summary>
    private WriteOutcome GoalTransition(string goal, GoalActionRequest request, string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return Refuse("The acting principal must be a ULID.");
        }

        WriteOutcome outcome;
        Problem? retirementProblem = null;
        List<string> flying = [];
        var notices = new List<string>();
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? current = GoalView.Find(model, goal);
            if (current is null)
            {
                return NotFound($"No goal has id {goal}.");
            }

            string status = GoalRules.Status(model, current);
            if (request.ExpectedActiveStatusHash is { } expected &&
                (action != "pause" || current.Id != goal || status != "active" ||
                 ActiveGoalStatusHash(model, current) != expected))
            {
                return Refuse("The reviewed active goal status changed. Read it again before requesting a pause.");
            }

            if (request.ExpectedActiveStatusHash is not null && session.Manifest.RecordFormat < 3)
            {
                return WriteOutcome.Fail(new("unsupported", "A reviewed pause requires record format 3 to retain the active status it was reviewed against.", []));
            }

            bool ended = status == "achieved" || GoalRules.Ended.IndexOf(status) >= 0;
            string? refusal = action switch
            {
                _ when ended => status == "achieved" ? $"Goal {current.Id} was achieved; a new objective is a new goal." : $"Goal {current.Id} ended as {status}; a new objective is a new goal.",
                not "stop" when status == "closed" => $"Goal {current.Id}'s run was closed; it is accepted or stopped, or a revision of it is proposed, and the run is never resumed.",
                "activate" when status != "proposed" => status == "active" ? $"Goal {current.Id} is already active." : $"Goal {current.Id} is {status}; resume it instead.",
                "resume" when status is not ("paused" or "budget-limited" or "blocked") => status == "proposed" ? $"Goal {current.Id} was never activated; activate it." : $"Goal {current.Id} is already active.",
                "pause" when status != "active" => $"Goal {current.Id} is {status}, not active.",
                _ => null,
            };
            if (refusal is not null)
            {
                return Refuse(refusal);
            }

            string sponsor = EstateModel.BodyString(current, "sponsor") ?? "?";
            if (action is "activate" or "resume")
            {
                IReadOnlyList<(string Code, string Message)> refusals = GoalRules.ActivationRefusals(model, current, request.By, DateTimeOffset.UtcNow);
                if (refusals.Count > 0)
                {
                    return Refuse(string.Join(" ", refusals.Select(r => r.Message)));
                }

                if (FlowPathRefusal(model, current) is Problem paths)
                {
                    return WriteOutcome.Fail(paths);
                }
            }
            else if (request.By != sponsor && !GoalRules.AccepterOf(model, current).Decides(model, request.By))
            {
                return Refuse($"Only the goal's sponsor, {sponsor}, or an operator for a goal an agent sponsors, {(action == "pause" ? "pauses" : "stops")} it.");
            }

            (string next, string note) = action switch
            {
                "activate" => ("active", "Activated by its sponsor, which grants its budget."),
                "resume" => ("active", "Resumed by its sponsor, which grants its budget again."),
                "pause" => ("paused", "Paused by its sponsor."),
                _ => ("abandoned", "Stopped by its sponsor."),
            };
            var body = new JsonObject { ["status"] = next, ["note"] = string.IsNullOrWhiteSpace(request.Note) ? note : request.Note };
            if (request.ExpectedActiveStatusHash is { } activeStatus)
                body["activeStatusHash"] = activeStatus;
            using JsonDocument document = JsonDocument.Parse(body.ToJsonString());
            outcome = WriteLocked(new RecordDraft("goal-status", request.By, document.RootElement, current.Reference), model);
            // From 0.9.4 (GOAL-07; design/standing-agents.md § 5): a pause with stop-runs asks the goal's runs in flight to stop, and a standing
            // agent's stop asks them always and retires its work order; the stops are asked once the status is recorded.
            bool standing = StandingAgents.IsStanding(current);
            if (!outcome.Ok || !((action == "pause" && request.StopRuns) || (action == "stop" && standing)))
            {
                return outcome;
            }

            if (action == "stop" && standing && FlowRuns.Work(model, current) is RecordEnvelope order
                && EstateStatus.WorkItems(model).FirstOrDefault(i => i.Id == order.Id)?.Status is not ("accepted" or "retired"))
            {
                var retiring = new JsonObject { ["status"] = "retired", ["note"] = $"Retired with standing agent {current.Id}, which its sponsor stopped: no occurrence of it is carried again." };
                using JsonDocument retired = JsonDocument.Parse(retiring.ToJsonString());
                WriteOutcome retirement = WriteLocked(new RecordDraft("work-status", request.By, retired.RootElement, order.Reference), session.Load());
                retirementProblem = retirement.Problem;
                notices.Add(retirement.Ok ? $"Work order {EstateModel.BodyString(order, "key") ?? order.Id} is retired (work-status {retirement.Written!.Id})." : $"Work order {EstateModel.BodyString(order, "key") ?? order.Id} was not retired: {retirement.Problem!.Message}");
            }

            IReadOnlyList<string> goals = model.Chain(current);
            flying = [.. AgentRuns.All(model).Where(r => r.InFlight && r.Goal is not null && goals.Contains(r.Goal)).Select(r => r.Id)];
        }

        var stopsWithFindings = new List<RunStopResponse>();
        foreach (string run in flying)
        {
            RunStopResponse stop = RunStop(run, new RunStopRequest(request.By, action == "stop" ? "its goal was stopped" : "its goal was paused with its runs stopped"));
            notices.Add(stop.Message);
            if (stop.Problem is { Findings.Count: > 0 }) stopsWithFindings.Add(stop);
        }

        if (flying.Count == 0)
        {
            notices.Add("No run of the goal was in flight.");
        }

        return outcome with
        {
            Notices = [.. outcome.Notices ?? [], .. notices],
            RunStops = stopsWithFindings.Count > 0 ? stopsWithFindings : null,
            RetirementProblem = retirementProblem,
        };
    }

    /// <summary>
    /// The reviewer's independence of the content, as the record's rules judge it from the estate's records: self when it revised the
    /// content (this review, the estate file's latest revision, or another repository's latest revising review), else operator or
    /// independent agent. For another repository's document it is only the default for a reviewer without the builder role.
    /// </summary>
    private static string DocumentIndependence(EstateModel model, RecordEnvelope declaration, string by, string outcome)
    {
        string? path = EstateModel.BodyString(declaration, "path");
        IReadOnlyList<string> chain = model.Chain(model.Latest(declaration));
        RecordEnvelope? revision = EstateModel.BodyString(declaration, "repository") is null
            ? model.OfType("document-revision").Where(r => EstateModel.BodyString(r, "path") == path).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault()
            : model.OfType("document-review").Where(r => r.Subject is not null && chain.Contains(r.Subject.Id) && EstateModel.BodyString(r, "outcome") == "revised").OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
        if (outcome == "revised" || revision?.By == by)
        {
            return "self";
        }

        return model.HasRole(by, Roles.Operator) ? "operator" : "independent-agent";
    }

    /// <inheritdoc />
    public IReadOnlyList<ReleaseRow> Releases() => releaseCoordination.Releases(McpActive ? McpCanServe : null);

    /// <inheritdoc />
    IReadOnlyList<ProviderRow> IEstateApi.Providers() => ProviderRows();

    /// <summary>The provider and adapter implementations available to this service, with their declared settings.</summary>
    public IReadOnlyList<ProviderRow> ProviderRows()
    {
        var rows = new List<ProviderRow>();
        foreach (IPackageRegistryProvider provider in Providers.PackageRegistries)
        {
            rows.Add(Row(provider.Provider, "package-registry", provider.Descriptor));
        }
        foreach (IReleaseProvider provider in Providers.ReleaseProviders)
        {
            rows.Add(Row(provider.Provider, "release", provider.Descriptor));
        }

        foreach (ISecurityAdvisoryReader reader in Providers.SecurityAdvisoryReaders)
        {
            rows.Add(Row(reader.Provider, "security-advisories", reader.Descriptor));
        }

        foreach (ISourceAdapter adapter in Providers.SourceAdapters)
        {
            rows.Add(Row(adapter.Kind, "source", adapter.Descriptor));
        }

        foreach (IAgentLauncher launcher in Providers.Launchers)
        {
            rows.Add(Row(launcher.Launcher, "launcher", launcher.Descriptor) with { Execution = JsonSerializer.SerializeToElement(launcher.ExecutionCapabilities, ProtocolJson.Options) });
        }

        foreach (IWorkspaceProvider workspaces in Providers.Workspaces)
        {
            rows.Add(Row(workspaces.Kind, "workspace", workspaces.Descriptor));
        }

        return rows;
    }

    /// <inheritdoc />
    public ReleaseResponse ReleaseCheck(ReleaseSubmitRequest request)
    {
        return releaseCoordination.ReleaseCheck(request, McpActive ? ReleaseCheckView : null);

        EstateModel ReleaseCheckView(EstateModel judged, string product)
        {
            if (judged.ById.TryGetValue(product, out RecordEnvelope? selected) && selected.Type == "product")
                RefuseMcpView(judged, [selected]);
            return McpReadView(judged);
        }
    }

    /// <inheritdoc />
    public ReleaseResponse ReleaseSubmit(ReleaseSubmitRequest request) => releaseCoordination.ReleaseSubmit(request);

    /// <inheritdoc />
    public ReleaseResponse ReleaseObserve(ReleaseObserveRequest request) => releaseCoordination.ReleaseObserve(request);

    private static ProviderRow Row(string provider, string kind, ProviderDescriptor descriptor) =>
        new(provider, kind, descriptor.Id, descriptor.Contract, descriptor.Status, descriptor.Operations, descriptor.Limitations, descriptor.DeclaredSettings.Select(s => new ProviderSettingRow(s.Name, s.Summary, s.Required, s.Default)).ToList(), descriptor.Destination, descriptor.ServedLocations);

    /// <inheritdoc />
    public (UpgradeResponse? Plan, Problem? Problem) Upgrade(UpgradeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            EstateModel model = session.Read();
            RecordEnvelope? missingInventory = CheckedChangeUpgrade.InventoryRecoveryCandidate(model);
            bool repairingInstalledConversion = model.Manifest?.Version == request.Version
                && CheckedChangeUpgrade.ReadsList(model.Manifest.Describe())
                && (missingInventory is not null || MissingConversionRequests(model).Length > 0);
            if (model.Findings.Any(finding => finding.Severity == Severity.Error
                && !(repairingInstalledConversion && (CheckedChangeUpgrade.IsConversionForkFinding(model, finding)
                    || missingInventory is not null && finding.Code == CheckedChangeUpgrade.RefusalCode
                        && finding.Location == missingInventory.ExpectedPath))))
                return (null, new Problem("invalid", "The estate has errors; resolve them before upgrading.", ToFindings(model.Findings, "not upgraded").Findings));

            if (CheckUpgradePin(model, out string? pinCommit) is { } pinProblem)
                return (null, pinProblem);
            UpgradeRepository? restoreRepository = pinCommit is null ? null : RestoreRepository(pinCommit);

            UpgradePlan plan;
            AuthoredRecord? dependency = null;
            try
            {
                (plan, dependency) = PlanUpgrade(model, request);
            }
            catch (InvalidOperationException exception)
            {
                return (null, new Problem("refused", exception.Message, []));
            }

            repairingInstalledConversion = repairingInstalledConversion && plan.FromPin == plan.ToPin;
            CheckedChangeRecoveryPlan? recoveryPlan = null;
            if (repairingInstalledConversion && missingInventory is not null)
            {
                (recoveryPlan, _, Problem? recoveryProblem) = PlanCheckedChangeRecovery(model, missingInventory, request, compareBases: true);
                if (recoveryProblem is not null) return (null, recoveryProblem);
            }
            else if (request.ConfirmCheckedChangeInventory is not null || request.ExcludeCheckedChangeHeads is { Count: > 0 }
                || request.IncludeCheckedChangeHeads is { Count: > 0 }
                || request.RemoveCheckedChangeDeclarations is { Count: > 0 })
                return (null, CheckedChangeConversionProblem("The installed release has no missing checked-change inventory to recover."));
            if (!repairingInstalledConversion && missingInventory is not null)
                return (null, new Problem("refused", CheckedChangeUpgrade.InventoryRequired, []));

            bool enablesCheckedChangeLists = !CheckedChangeUpgrade.ReadsList(plan.FromPin) && CheckedChangeUpgrade.ReadsList(plan.ToPin);
            if (!repairingInstalledConversion && CheckedChangeUpgrade.ReadsList(plan.ToPin)
                && model.CheckedRepositoryConflict(enablesCheckedChangeLists ? CheckedChangeUpgrade.UpgradeProductHeads(model) : null) is { } conflict)
            {
                string products = string.Join(", ", conflict.Products.Select(product => $"'{EstateModel.BodyString(product, "name")}' ({product.Id})"));
                string message = $"Repository '{conflict.Repository}' is declared for checked changes by {products}. "
                    + "While the estate is still on its current pin, revise the other products to remove their changes declarations, leaving one owner. Then rerun the upgrade.";
                return (null, new Problem(ProductChanges.RepositoryCode, message, [new("error", ProductChanges.RepositoryCode, "product.changes", message)]));
            }

            // Generated members whose bytes are exactly an earlier generator implementation's output move to the current bytes with the
            // migration; a member that differs in any other way was edited, stays as it is, and the estate check keeps reporting it.
            ImmutableArray<GeneratedMemberUpgrade> regenerated = GeneratedDocumentUpgrade.Prepare(model);
            // From 0.9.4 (FIX-145): whether the release pinned before reads the estate after, decided before anything is applied.
            // A migration recorded before its manifest moved names the move this upgrade continues.
            RecordEnvelope? pending = UpgradeProgress.Pending(model);
            if (pending is not null && (EstateModel.BodyString(pending, "toPin") != plan.ToPin || EstateModel.BodyString(pending, "release") != plan.Release.Id))
                return (null, new Problem("refused", $"Migration {pending.Id} to {EstateModel.BodyString(pending, "toPin")} is recorded and the manifest has not moved; finish that upgrade before upgrading to {plan.ToPin}. Nothing changed.", []));

            if (RefuseCheckedChangePinMove(model, plan, request) is Problem pinRefusal) return (null, pinRefusal);
            bool movingToListRelease = CheckedChangeUpgrade.ReadsList(plan.ToPin) && plan.FromPin != plan.ToPin;
            if (movingToListRelease && (request.Check || pending is not null)
                && CheckFutureUpgradePin(model, plan, pending is null ? PreviewCheckedChangePinMove(model, plan, request, dependency) : [],
                    preview: pending is null) is Problem invalidTarget)
                return (null, invalidTarget);

            bool instructionRequestNeeded = NeedsInstructionRequest(model, plan.FromPin, plan.ToPin, plan.ToFormat, pending);
            bool conversionRequestsNeeded = CheckedChangeUpgrade.ReadsList(plan.ToPin)
                && (missingInventory is not null || MissingConversionRequests(model).Length > 0);
            if (!CheckedChangeUpgrade.ReadsList(plan.ToPin) && (model.OfType("product").Any(product => CheckedChangeUpgrade.IsList(product.Body))
                || model.OfType("operator-request").Any(record => record.Subject?.Type == "migration" && CheckedChangeUpgrade.IsRequest(record))))
                return (null, new Problem("refused", $"Release {request.Version} cannot read this estate's checked-change conversion. Choose release {CheckedChangeUpgrade.Version} or later. Nothing changed.", []));
            UpgradeReadability readability = UpgradeReturns.Check(model, plan, EstateUpgrade.ManifestAfter(session.Manifest, plan),
                [.. dependency is null ? Array.Empty<string>() : ["record:observation/vericairn-release"],
                 .. instructionRequestNeeded ? ["record:operator-request/instruction-review"] : Array.Empty<string>(),
                 .. conversionRequestsNeeded && plan.Release.Type != "release" ? ["record:operator-request/checked-change-conversion"] : Array.Empty<string>(),
                 .. global::Vericairn.Records.History.SignedHistory.Adopted(model) ? ["record:history-checkpoint"] : Array.Empty<string>()]);
            string[] legacyEstateFiles = [.. regenerated.Select(member => member.Path).Append(EstateLayout.ManifestPath)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            var response = new UpgradeResponse(plan.FromPin, plan.ToPin, plan.FromFormat, plan.ToFormat, plan.Migrations, plan.Release.Id, plan.Artifacts, false, null, plan.Anchored.Count == 0 ? null : [.. plan.Anchored.Select(a => a.Id)])
                { Line = plan.Line, Channel = plan.Channel, Regenerated = [.. regenerated.Select(m => m.Path)], Return = ReturnOf(readability, restoreRepository?.Commit, restoreRepository?.Clean, legacyEstateFiles, OperatingSystem.IsWindows()), CheckedChangeRecovery = recoveryPlan };
            if (request.Check)
            {
                return (response, null);
            }

            string manifestPath = Path.Combine(session.Root, EstateLayout.ManifestPath);
            if (plan.Migrations.Count == 0 && EstateFiles.ReadAllBytes(session.Root, EstateLayout.ManifestPath).AsSpan().SequenceEqual(EstateUpgrade.ManifestAfter(session.Manifest, plan)))
            {
                // Only an upgrade moves a manifest to a release, so a release pin that no migration record names was moved by a run
                // that stopped before recording the move.
                if (model.Manifest!.Mode == "release" && model.Manifest.Release is null && missingInventory is null
                    && !model.OfType("migration").Any(m => EstateModel.BodyString(m, "toPin") == plan.ToPin))
                {
                    return (null, new Problem("refused", $"The manifest is pinned to {plan.ToPin}, and no migration record names that pin: an earlier upgrade stopped after it moved the manifest and before it recorded the move. Inspect the repository's last change to {EstateLayout.ManifestPath}, then record that migration with `vericairn records new migration`, naming its fromPin, toPin {plan.ToPin}, fromFormat, toFormat {plan.ToFormat}, the steps it ran and release {plan.Release.Id}. Nothing changed.", []));
                }

                if (conversionRequestsNeeded)
                {
                    RecordEnvelope? installed = CheckedChangeUpgrade.InventoryMigration(model) ?? missingInventory ?? model.OfType("migration").LastOrDefault(migration =>
                        EstateModel.BodyString(migration, "toPin") == plan.ToPin && EstateModel.BodyString(migration, "release") == plan.Release.Id);
                    if (installed is null)
                        return (null, new Problem("refused", "The installed pin has no migration to pin the checked-change conversion request. Resolve the interrupted upgrade before converting the declaration.", []));
                    EnableUpgradeWrites();
                    if (RecordConversionRequests(request, plan.ToPin, installed) is Problem refusal) return (null, refusal);
                }

                // Reapplying the installed target leaves generated members as they are.
                return (response with { Regenerated = [] }, null);
            }

            if (request.By is null || !Ulid.IsValid(request.By))
            {
                return (null, new Problem("refused", "The principal applying the upgrade must be a ULID.", []));
            }

            // A one-way upgrade is applied only on the explicit confirmation; one already recorded is finished without it.
            if (pending is null && readability.Readability == UpgradeReadability.OneWay && !request.OneWay)
            {
                return (null, new Problem("one-way", $"This upgrade is one-way: {string.Join("; ", readability.Reasons)}. After it, {plan.FromPin} cannot read this estate, and returning to it means restoring the pre-upgrade files and keeping later records separately as the return steps describe. Nothing changed. To apply it, run it again with --one-way.", []));
            }

            // The migration that anchors the unsigned admissions decides which of them keep counting, so it is the operator's, or an
            // administrator's, and it is signed; refuse before anything changes rather than leave the estate's admissions to a check.
            if (plan.Anchored.Count > 0)
            {
                string anchoredIds = string.Join(", ", plan.Anchored.Select(a => a.Id));
                string? rootOperator = model.RootOperator;
                if (request.By != rootOperator && !model.HasScope(request.By, Scopes.Administer))
                {
                    return (null, new Problem("refused", $"Moving to record format 2 anchors the admissions recorded without a signature ({anchoredIds}), and the migration that anchors them is the operator's or a principal's with the 'administer' scope; run the upgrade as one of them. Nothing changed.", []));
                }

                using JsonDocument probe = JsonDocument.Parse("{}");
                if (ResolveSigner(model, new RecordDraft("migration", request.By, probe.RootElement), out IRecordSigner? signer) is not null || signer is null)
                {
                    return (null, new Problem("refused", $"The migration that anchors the admissions recorded without a signature ({anchoredIds}) is signed, and principal {request.By} has no admitted device whose key this machine holds; run the upgrade where one is held. Nothing changed.", []));
                }
            }

            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return (null, denied);
            }

            if (dependency is not null)
            {
                (AuthoredRecord? signed, Problem? refusal) = AuthorLocked(new RecordDraft("observation", request.By, dependency.Envelope.Body,
                    dependency.Envelope.Subject, At: dependency.Envelope.AtTime, Id: dependency.Envelope.Id, Format: dependency.Envelope.Format), model);
                if (signed is null) return (null, refusal);
                dependency = signed;
                plan = EstateUpgrade.Plan(model, signed.Envelope, request.Line, request.Channel);
            }

            if (pending is not null)
            {
                if (InstructionReviewUpgrade.Applies(plan.FromPin, plan.ToPin)
                    && ExistingInstructionRequest(model, pending) is { } existing
                    && !InstructionInventoryMatches(model, existing))
                {
                    string message = $"{InstructionInventoryMismatch(existing)} {InstructionInventoryRepair} Then rerun the upgrade.";
                    return (null, new Problem("refused", message,
                        [new("error", "operator-request.instructions", "operator-request", message)]));
                }

                // The steps' files and the migration record were written before the run stopped; only the manifest remains.
                try
                {
                    EnableUpgradeWrites();
                    if (instructionRequestNeeded)
                    {
                        (AuthoredRecord? instruction, Problem? refusal) = InstructionRequest(model, pending);
                        if (instruction is null) return (null, refusal);
                        (IReadOnlyList<RecordWritten> recorded, Problem? problem) = StoreTogetherLocked([instruction],
                            "Record the upgrade instruction-file review request.", null);
                        if (recorded.Count == 0) return (null, problem);
                    }
                    ReplaceManifest(manifestPath, EstateUpgrade.ManifestAfter(session.Manifest, plan));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return (null, new Problem("refused", $"Migration {pending.Id} is recorded, and the manifest still could not be replaced: {exception.Message} Rerun the upgrade to finish it.", []));
                }

                // The run that recorded the migration recorded its restore point; finishing it records none.
                if (RecordConversionRequests(request, plan.ToPin, pending) is Problem conversionRefusal) return (null, conversionRefusal);
                return (response with { Applied = true, Migration = new RecordWritten(pending.ExpectedPath, pending.Id, pending.ComputedHash), Regenerated = [], Return = null }, null);
            }

            // Migrations stage their files first; nothing is written until every step succeeded.
            var context = new MigrationContext(session.Root, model);
            foreach (IRecordFormatMigration step in EstateUpgrade.Steps(plan))
            {
                try
                {
                    step.Apply(context);
                }
                catch (Exception exception) when (exception is InvalidOperationException or IOException or ArgumentException or JsonException)
                {
                    return (null, new Problem("refused", $"Migration {step.Name} failed and nothing changed: {exception.Message}", []));
                }
            }

            string[] estateFiles = [.. legacyEstateFiles.Concat(context.Staged.Keys).Distinct(StringComparer.Ordinal)];

            // From 0.9.4 (FIX-145): the restore point is recorded before anything is written; without it nothing is applied.
            RestorePoint? captured = null;
            try
            {
                captured = UpgradeReturns.Record(session, plan.FromPin, plan.ToPin, restoreRepository?.Commit, restoreRepository?.Clean,
                    PolicyClock.GetUtcNow(), estateFiles);
                UpgradeStage?.Invoke("restore-point");
                UpgradeReturns.VerifyEstateFiles(captured, session.Root, verifyOriginal: true);
            }
            catch (Exception exception) when (exception is SqliteExportException or UpgradeRestorePointException)
            {
                // From 0.9.5 (FIX-174): a restore point without a checked copy of the live store, and of each database beside it, is no
                // way back, so the upgrade, one-way or not, is refused before it writes anything, saying what failed.
                if (captured is not null) UpgradeReturns.Discard(captured.Directory);
                return (null, new Problem("refused", $"The upgrade's restore point could not be recorded on this machine: {exception.Message}. Nothing was applied, and nothing changed.", []));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                if (captured is not null) UpgradeReturns.Discard(captured.Directory);
                return (null, new Problem("refused", $"The upgrade's restore point could not be recorded on this machine ({exception.GetType().Name}), so nothing was applied. Nothing changed.", []));
            }

            RestorePoint restore = captured;
            bool restoreKept = false;
            var changes = new List<string> { $"{EstateLayout.ManifestPath} pinned to {plan.ToPin} with the artifact hashes of release {plan.Release.Id}" };
            if (model.Manifest!.Line != plan.Line || model.Manifest.Channel != plan.Channel)
                changes.Add($"followed line/channel changed explicitly from {model.Manifest.Line}/{model.Manifest.Channel} to {plan.Line}/{plan.Channel}");
            if (model.Manifest.FirstAuthority is null && plan.FirstAuthority is { } firstAuthority)
                changes.Add($"{EstateLayout.ManifestPath} names admission {firstAuthority}, the root operator's first device admitting itself, as the estate's first authority");
            changes.AddRange(EstateUpgrade.Steps(plan).Select(step => $"{step.Name}: {step.Summary}"));
            if (instructionRequestNeeded) changes.Add("One operator request records the repository instruction-file inventory for human review.");
            changes.AddRange(CheckedChangeUpgrade.MigrationProductPins(model, plan.FromPin, plan.ToPin));
            changes.AddRange(context.Staged.Keys.Order(StringComparer.Ordinal).Select(relative => $"{relative} written by the migrations"));
            changes.AddRange(regenerated.GroupBy(m => (m.Destination, m.Earlier, m.Current)).OrderBy(g => g.Key.Destination, StringComparer.Ordinal)
                .ThenBy(g => g.Key.Earlier, StringComparer.Ordinal).Select(g => $"{g.Key.Destination}: {g.Count()} generated member{(g.Count() == 1 ? string.Empty : "s")} rewritten by {g.Key.Current}; each held exactly the bytes {g.Key.Earlier} wrote for the same sources"));
            string liveStore = restore.Files.Contains(Path.GetFileName(session.Live.Path), StringComparer.Ordinal) ? ", its live store included" : string.Empty;
            string beside = restore.WorkingTree switch
            {
                "clean" => string.Empty,
                "not-checked" => " with a working tree that could not be checked",
                _ => " with uncommitted changes beside it",
            };
            changes.Add(restore.Commit is { } restoreCommit
                ? $"restore point {restore.Id}: estate commit {restoreCommit}{beside} and this machine's local state, inventory {restore.StateHash}, kept on the machine that applied the upgrade; readability by {plan.FromPin}: {readability.Readability}"
                : $"restore point {restore.Id}: this machine's local state{liveStore}, inventory {restore.StateHash}, kept on the machine that applied the upgrade; readability by {plan.FromPin}: {readability.Readability}");
            using JsonDocument body = JsonDocument.Parse(EstateUpgrade.MigrationBody(plan, changes).ToJsonString());
            var migrationDraft = new RecordDraft("migration", request.By, body.RootElement,
                Subject: VericairnReleaseObservation.Is(plan.Release) ? plan.Release.Reference : null, Format: Math.Min(plan.ToFormat, RecordFormats.Current));
            (AuthoredRecord? migration, Problem? migrationRefusal) = AuthorLocked(migrationDraft, model, permitCheckedChangeInventory: true);
            if (migration is null)
            {
                UpgradeReturns.Discard(restore.Directory);
                return (null, migrationRefusal);
            }

            AuthoredRecord[] proposed = dependency is null ? [migration] : [dependency, migration];
            if (instructionRequestNeeded)
            {
                (AuthoredRecord? instruction, Problem? refusal) = InstructionRequest(model, migration.Envelope);
                if (instruction is null)
                {
                    UpgradeReturns.Discard(restore.Directory);
                    return (null, refusal);
                }
                proposed = [.. proposed, instruction];
            }
            // In an estate that has adopted history checkpoints the upgrade writes one with trigger upgrade in the same batch, signed by the
            // device then writing (design/release-procedure.md § 7). A checkpoint that cannot be written never blocks the upgrade; the
            // response says why. Migrations that rewrite record files would change what it lists, so none is written with them.
            // Objects a prepared checkpoint stored are removed again unless the checkpoint itself is stored.
            PreparedCheckpoint? upgradePrepared = null;
            bool keepCheckpointObjects = false;
            try
            {
                TriggeredCheckpoint? upgradeCheckpoint = null;
                FindingList validationFindings = new();
                Problem? storageProblem = null;
                (UpgradeResponse?, Problem?) RefuseUpgrade(Problem? problem)
                {
                    Problem? refusal = IncludeFindings(IncludeFindings(problem, storageProblem), upgradeCheckpoint?.Problem);
                    return (null, refusal is null ? null : WithValidationFindings(refusal, validationFindings));
                }

                if (global::Vericairn.Records.History.SignedHistory.Adopted(model))
                {
                    (PreparedCheckpoint? checkpoint, Problem? checkpointProblem) = context.Staged.Keys.Any(k => k.StartsWith(EstateLayout.RecordsDirectory + "/", StringComparison.Ordinal))
                        ? (null, new Problem("refused", "The migrations rewrite record files, so no history checkpoint was written with the upgrade; the next checkpoint witnesses them.", []))
                        : CheckpointLocked(LoadWith(proposed), "upgrade", request.By);
                    upgradePrepared = checkpoint;
                    if (checkpoint is null)
                    {
                        if (checkpointProblem is not null)
                            upgradeCheckpoint = SkippedCheckpoint("upgrade", checkpointProblem.Message, checkpointProblem);
                    }
                    else if (JudgeProposedLocked([.. proposed, checkpoint.Record], permitCheckedChangeInventory: true) is Problem refusedCheckpoint)
                    {
                        upgradeCheckpoint = SkippedCheckpoint("upgrade",
                            "The history checkpoint was refused, so the upgrade was written without it: " + refusedCheckpoint.Message, refusedCheckpoint);
                    }
                    else
                    {
                        proposed = [.. proposed, checkpoint.Record];
                        upgradeCheckpoint = new TriggeredCheckpoint("upgrade", null, null);
                    }
                }

                if (JudgeProposedLocked(proposed, out validationFindings, permitCheckedChangeInventory: true) is Problem rejected) return RefuseUpgrade(rejected);
                if (movingToListRelease && CheckFutureUpgradePin(model, plan, proposed) is Problem invalidPin) return RefuseUpgrade(invalidPin);
                if (PrepareWriteDocuments(model, proposed, out DocumentChangePlan generated) is Problem documentRefusal) return RefuseUpgrade(documentRefusal);
                string[] additionalFiles = [.. generated.Changes.Select(change => change.Path).Except(estateFiles, StringComparer.Ordinal)];
                if (additionalFiles.Length > 0)
                {
                    try
                    {
                        restore = UpgradeReturns.ExtendEstateFiles(session, restore, additionalFiles);
                        UpgradeReturns.VerifyEstateFiles(restore, session.Root);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                    {
                        return RefuseUpgrade(new Problem("refused", $"The upgrade's restore point could not keep the generated files: {exception.Message}. Nothing was applied, and nothing changed.", []));
                    }
                }

                var previousContents = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
                var createdDirectories = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    EnableUpgradeWrites();
                    foreach ((string relative, byte[] bytes) in context.Staged.OrderBy(s => s.Key, StringComparer.Ordinal))
                    {
                        string full = Path.Combine(session.Root, relative.Replace('/', Path.DirectorySeparatorChar));
                        previousContents[relative] = EstateFiles.TryReadAllBytes(session.Root, relative);
                        string? parent = Path.GetDirectoryName(full);
                        while (parent is not null && parent != session.Root && !Directory.Exists(parent))
                        {
                            createdDirectories.Add(parent);
                            parent = Path.GetDirectoryName(parent);
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                        File.WriteAllBytes(full, bytes);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    RestoreFiles(session.Root, previousContents, createdDirectories);
                    return RefuseUpgrade(new Problem("refused", $"The upgrade could not write its files and was undone: {exception.Message}", []));
                }

                UpgradeStage?.Invoke("staged");
                IReadOnlyList<RepositoryObservation> exposureBaselines = RepositoryHeadsAtExposureAdoption(model, plan);
                // The migration record comes before the manifest: a run that stops between them leaves a record that says what to finish,
                // never a moved manifest with nothing recording the move.
                IReadOnlyList<RecordWritten> written;
                (written, storageProblem) = StoreTogetherLocked(proposed, "Pin a published Vericairn release and record its migration.", null, null,
                    regenerated.IsEmpty ? null : [.. regenerated.Select(m => m.Change)], permitCheckedChangeInventory: true);
                RecordWritten? stored = written.FirstOrDefault(r => r.Id == migration.Envelope.Id);
                if (upgradeCheckpoint is { Skipped: null } && proposed[^1].Envelope.Type == "history-checkpoint")
                {
                    RecordWritten? checkpointWritten = written.FirstOrDefault(r => r.Id == proposed[^1].Envelope.Id);
                    keepCheckpointObjects = checkpointWritten is not null;
                    upgradeCheckpoint = checkpointWritten is null
                        ? SkippedCheckpoint("upgrade", "The history checkpoint was not stored: " + (storageProblem?.Message ?? "no reason was given."), storageProblem)
                        : upgradeCheckpoint with { Written = checkpointWritten };
                }

                var outcome = new WriteOutcome(stored, storageProblem);
                if (outcome.Written is null)
                {
                    RestoreFiles(session.Root, previousContents, createdDirectories);
                    if (written.Count > 0)
                        return RefuseUpgrade(new Problem("reconcile-required", $"Verified dependency observation {written[0].Id} was stored, but its migration was not. Inspect the interrupted batch with estate reconcile before retrying the upgrade; the manifest has not moved.", []));
                    return RefuseUpgrade(outcome.Problem);
                }

                // The migration names the restore point, so it is kept from here, whatever stops the run before the manifest moves.
                restoreKept = true;
                foreach (RepositoryObservation baseline in exposureBaselines)
                    RepositoryBaselines.Remember(session.Manifest.Estate, baseline);
                if (instructionRequestNeeded && !written.Any(record => proposed.Any(proposal => proposal.Envelope.Id == record.Id
                    && proposal.Envelope.Type == "operator-request")))
                    return RefuseUpgrade(new Problem("reconcile-required", "The migration was recorded but its instruction-file review request was not. Reconcile the interrupted batch and retry the upgrade.", []));
                UpgradeStage?.Invoke("recorded");
                try
                {
                    ReplaceManifest(manifestPath, EstateUpgrade.ManifestAfter(session.Manifest, plan));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return RefuseUpgrade(new Problem("refused", $"Migration {outcome.Written.Id} is recorded, and the manifest could not be replaced: {exception.Message} Rerun the upgrade to finish it; the estate check reports upgrade.incomplete until then.", []));
                }

                if (RecordConversionRequests(request, plan.ToPin, migration.Envelope) is Problem conversionRefusal) return RefuseUpgrade(conversionRefusal);
                return (response with { Applied = true, Migration = outcome.Written, Checkpoint = upgradeCheckpoint, Return = response.Return! with
                    {
                        RestorePoint = new UpgradeRestorePoint(restore.Id, restore.CreatedAt, restore.Commit, restore.Clean,
                            restore.Directory, restore.StateHash, restore.Files) { WorkingTree = restore.WorkingTree },
                    } },
                    storageProblem is null ? null : WithValidationFindings(storageProblem, validationFindings));
            }
            finally
            {
                if (upgradePrepared is not null && !keepCheckpointObjects) RemoveObjects(upgradePrepared);
                if (!restoreKept) UpgradeReturns.Discard(restore.Directory);
            }
        }
    }

    /// <inheritdoc />
    public (ExportResponse? Export, Problem? Problem) Export(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Output))
        {
            return (null, new Problem("invalid", "An output path is required.", []));
        }

        if (request.By is not null && !Ulid.IsValid(request.By))
        {
            return (null, new Problem("invalid", "The exporting principal must be a ULID.", []));
        }

        lock (gate)
        {
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is Problem denied)
            {
                return (null, denied);
            }

            try
            {
                ExportSummary summary = EstateExport.Write(session, request.Output, request.By);
                return (new ExportResponse(summary.Id, summary.Estate, summary.CreatedAt, summary.Profile, summary.Records, summary.Objects, summary.Documents, summary.InventoryHash, Path.GetFullPath(request.Output), model.Findings.HasErrors), null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                return (null, new Problem("refused", exception.Message, []));
            }
        }
    }

    /// <inheritdoc />
    public DecisionsResponse Decisions()
    {
        lock (gate)
        {
            EstateModel model = McpReadView(session.Load());
            using JsonDocument json = JsonDocument.Parse(DecisionView.RenderJson(model));
            return new DecisionsResponse(DecisionView.RenderList(model), json.RootElement.Clone());
        }
    }

    /// <inheritdoc />
    public DecisionResponse? Decision(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? decision = DecisionView.Find(model, id);
            if (decision is not null) RefuseMcpView(model, [decision]);
            return decision is null ? null : new DecisionResponse(DecisionView.Render(model, decision), decision.Body.Clone());
        }
    }

    /// <summary>
    /// The encoded public key of a device that is current and admitted now, or null; what request authentication relies on. Read as
    /// <see cref="Standing(string)"/> reads, so a revocation counts from the next call on.
    /// </summary>
    public string? AdmittedDevicePublicKey(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        EstateModel model = StandingModel();
        lock (standingJudgment)
        {
            if (!model.ById.TryGetValue(deviceId, out RecordEnvelope? record) || record.Type != "device")
            {
                return null;
            }

            RecordEnvelope device = model.Latest(record);
            return model.IsCurrent(device) && SignatureChecks.IsAdmitted(model, device) ? EstateModel.BodyString(device, "publicKey") : null;
        }
    }

    /// <summary>
    /// A device as request authentication sees it now, by the id of any of its records: its identity, principal, current key,
    /// permitted profiles and admission (admitted, revoked or not admitted); null when the id names no device. Read from the canonical
    /// records as they are at the call, so a revocation counts from the next request on, whichever process records it; the records are
    /// read again only when they have changed, so a request that has proved nothing yet never makes the runtime reload the estate.
    /// </summary>
    public DeviceStanding? Standing(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        EstateModel model = StandingModel();
        lock (standingJudgment)
        {
            return Standing(model, deviceId);
        }
    }

    // The model device standing is read from, with the stamp of the records it was read from. A request authenticates before it has
    // proved anything, so it never reloads the estate: the records are read again only when their stamp changes, which a write here,
    // another process's write or a pull does. Authentication also precedes read-only submission checks, so the canonical records are
    // observed without refreshing the live cache or its metadata.
    private sealed record StandingSource(EstateSession.CanonicalStamp Stamp, EstateModel Model);

    private StandingSource? standingSource;
    private long standingLoads;
    // A kept model is shared by concurrent requests and judged by one at a time, as every other model is judged under the gate.
    private readonly object standingJudgment = new();

    /// <summary>How many times device standing has read the records afresh: once per change to them, never once per request.</summary>
    internal long StandingLoads => Interlocked.Read(ref standingLoads);

    private EstateModel StandingModel()
    {
        // A working tree is stamped without the gate, so a request naming an unchanged estate does not wait for the estate's operations.
        if (session.Profile == "repository-synced" && Volatile.Read(ref standingSource) is { } kept && kept.Stamp == session.TreeStamp())
        {
            return kept.Model;
        }

        lock (gate)
        {
            // The live store is reached under the gate; its stamp is a snapshot generation and costs no read while nothing changed.
            EstateSession.CanonicalStamp stamp = session.Stamp();
            if (standingSource is { } current && current.Stamp == stamp)
            {
                return current.Model;
            }

            EstateModel model = EstateLoader.Load(session.Root, session.CanonicalFiles(), null, context: session.Judgments);
            Interlocked.Increment(ref standingLoads);
            // Kept only when nothing changed while the records were read, so a kept model is never older than its stamp says.
            if (session.Stamp() == stamp)
            {
                Volatile.Write(ref standingSource, new StandingSource(stamp, model));
            }

            return model;
        }
    }

    /// <summary>A device's standing in a model already loaded.</summary>
    internal static DeviceStanding? StandingIn(EstateModel model, string deviceId) => Standing(model, deviceId);

    private static DeviceStanding? Standing(EstateModel model, string deviceId)
    {
        if (!model.ById.TryGetValue(deviceId, out RecordEnvelope? record) || record.Type != "device")
        {
            return null;
        }

        RecordEnvelope device = model.Latest(record);
        RecordEnvelope? admission = SignatureChecks.AdmissionOf(model, device);
        string state = model.IsCurrent(device) && SignatureChecks.IsAdmitted(model, device) ? "admitted" : admission is not null && EstateModel.BodyString(admission, "status") == "revoked" ? "revoked" : "not admitted";
        return new DeviceStanding(model.Chain(device)[0], EstateModel.BodyString(device, "principal") ?? string.Empty, EstateModel.BodyString(device, "publicKey") ?? string.Empty, ProfilesOf(device), state);
    }

    /// <summary>
    /// Why the runtime will not sign a write for a principal that a paired device asked for over the local network, or null: the device
    /// of the principal it would sign with needs its owner's presence at every signature, on this machine, from someone who did not ask.
    /// </summary>
    public string? PresenceRefusal(string principal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        lock (gate)
        {
            EstateModel model = session.Load();
            var write = new RecordDraft("work-order", principal, default);
            if (ResolveSigner(model, write, out IRecordSigner? signer) is not null || signer is null || !model.ById.TryGetValue(signer.DeviceId, out RecordEnvelope? device))
            {
                return null;
            }

            return EstateModel.BodyString(model.Latest(device), "presence") == "required"
                ? $"The runtime signs a write for {principal} with device {signer.DeviceId}, whose every signature needs its owner's presence on the runtime's machine; it does not ask that of the person there for a request from the local network. Record it on that machine, or give {principal} a device there that signs unattended."
                : null;
        }
    }

    /// <summary>
    /// The records a principal authored at or after a time (RFC 3339 UTC), oldest first: what a write a paired device asked for, whose
    /// outcome the runtime never kept, may have produced.
    /// </summary>
    public IReadOnlyList<string> WrittenSince(string principal, string since)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(since);
        lock (gate)
        {
            EstateModel model = session.Load();
            return [.. model.ById.Values.Where(r => r.By == principal && string.CompareOrdinal(r.At, since) >= 0).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => r.Id)];
        }
    }

    /// <summary>Whether a principal administers this estate now: it holds the operator role or a grant of the 'administer' scope.</summary>
    public bool Administers(string principal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        lock (gate)
        {
            EstateModel model = session.Load();
            return model.HasRole(principal, Roles.Operator) || model.HasScope(principal, Scopes.Administer, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// Why a device cannot be paired for a principal under an administrator here, or null when it can: the principal exists, the
    /// profiles are known, the administrator is the operator or holds the 'administer' scope, and the admission a pairing ends
    /// with can be signed on this machine as 'devices admit' signs it.
    /// </summary>
    public string? PairingRefusal(string principal, string by, IReadOnlyList<string> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (!Ulid.IsValid(principal) || !Ulid.IsValid(by))
        {
            return "The principal and the administrator are named by their ids (ULIDs).";
        }

        if (profiles.Count == 0)
        {
            return "A paired device is permitted at least one connectivity profile.";
        }

        if (profiles.FirstOrDefault(p => DeviceType.Profiles.IndexOf(p) < 0) is string unknown)
        {
            return $"Unknown profile '{unknown}'. Known: {string.Join(", ", DeviceType.Profiles)}.";
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            if (model.CurrentPrincipal(principal) is null)
            {
                return $"No principal {principal} in this estate.";
            }

            if (model.CurrentPrincipal(by) is null)
            {
                return $"No principal {by} in this estate.";
            }

            if (!model.HasRole(by, Roles.Operator) && !model.HasScope(by, Scopes.Administer, DateTimeOffset.UtcNow))
            {
                return $"Principal {by} is neither an operator nor holds the 'administer' scope; a device is paired under an administrator's authority.";
            }

            var admission = new RecordDraft("admission", by, default, new RecordReference("device", Ulid.NewUlid().Value, null));
            return ResolveSigner(model, admission, out _);
        }
    }

    /// <summary>What a pairing for a principal will record, decided when the runtime answers the device: the device record's id and time, its format, and who the principal is.</summary>
    public PairingPlan PairingPlan(string principal) => PairingPlan(principal, presence: false);

    /// <summary>
    /// What a pairing will record, with a second record id for the device's presence device when it asks for one and the principal is
    /// a person in an estate whose records name presence (format 2 or later).
    /// </summary>
    public PairingPlan PairingPlan(string principal, bool presence)
    {
        PairingPlan plan = PlanPairing(principal);
        return presence && plan.Format >= 2 && plan.PrincipalKind == "human" ? plan with { PresenceRecord = Ulid.NewUlid().Value } : plan;
    }

    private PairingPlan PlanPairing(string principal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        lock (gate)
        {
            EstateModel model = session.Load();
            DateTimeOffset now = PairingAttestation.EnrollmentTime();
            RecordEnvelope? owner = model.CurrentPrincipal(principal);
            long format = Math.Min(model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat, RecordFormats.Current);
            return new PairingPlan(
                Ulid.NewUlid(now).Value,
                RecordParser.FormatTimestamp(now),
                format,
                session.Manifest.Estate,
                model.CurrentEstate is RecordEnvelope estate ? EstateModel.BodyString(estate, "name") : null,
                principal,
                owner is null ? null : EstateModel.BodyString(owner, "name"),
                owner is null ? "unknown" : EstateModel.BodyString(owner, "kind") ?? "unknown");
        }
    }

    /// <summary>
    /// Records a paired device: its device record exactly as the device signed it, its own key proving possession, and then its
    /// admission under the administrator, signed by the administrator's admitted device on this machine. When the admission is
    /// refused the device record is removed again, so a pairing records both or neither.
    /// </summary>
    public (WriteOutcome Device, WriteOutcome? Admission) PairDevice(PairingPlan plan, IReadOnlyList<string> profiles, PairingDevice device, string signature, PairingAuthority issuer, string note)
    {
        (WriteOutcome written, WriteOutcome? admitted, _, _) = PairDevice(plan, profiles, device, signature, issuer, note, null, null);
        return (written, admitted);
    }

    /// <summary>
    /// Records a paired device and, from 0.9.0 (REMOTE-11), the presence device the same phone presented with it: a second key of the
    /// same principal, with verified or declared presence, the same profiles and the same issuer's authority. Both devices'
    /// signatures are verified before anything is written; the four records are judged together and stored as one batch, so a refused
    /// presence device records neither. Without a presence device this is the pairing of one device, as before.
    /// </summary>
    public (WriteOutcome Device, WriteOutcome? Admission, WriteOutcome? PresenceDevice, WriteOutcome? PresenceAdmission) PairDevice(PairingPlan plan, IReadOnlyList<string> profiles,
        PairingDevice device, string signature, PairingAuthority issuer, string note, PairingDevice? presence, string? presenceSignature)
    {
        if (presence is not null || presenceSignature is not null)
        {
            return PairDeviceWithPresence(plan, profiles, device, signature, issuer, note, presence, presenceSignature);
        }

        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(issuer);
        if (!RecordSigning.IsPublicKey(device.PublicKey))
        {
            return (Refuse("The device presented no usable P-256 public key."), null, null, null);
        }

        DateTimeOffset admittedAt = PairingAttestation.EnrollmentTime();
        if (PairingPresenceRefusal(plan, device, admittedAt, out AndroidAttestationEvidence? evidence) is { } invalidPresence)
        {
            return (WriteOutcome.Fail(invalidPresence), null, null, null);
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            if (PairingAuthorityRefusal(model, issuer) is string refusal)
            {
                return (WriteOutcome.Fail(new Problem("denied", refusal, [])), null, null, null);
            }

            RecordDraft draft;
            string hash;
            try
            {
                JsonObject body = PairedDeviceBody(plan, profiles, device, evidence);
                draft = DeviceRecords.Draft(plan.Principal, plan.Record, ParseAt(plan.At) ?? DateTimeOffset.UtcNow, plan.Format, body);
                hash = DeviceRecords.Hash(draft);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or CanonicalJsonException)
            {
                return (Refuse(exception.Message), null, null, null);
            }

            if (!RecordSigning.Verify(device.PublicKey, RecordSigning.Digest(hash), signature))
            {
                return (Refuse("The device's signature of its record does not verify with the key it presented; nothing was recorded."), null, null, null);
            }

            var signer = new PresignedSigner(plan.Record, hash, signature);
            WriteOutcome written = WriteLocked(draft, model, [signer]);
            if (!written.Ok)
            {
                return (written, null, null, null);
            }

            JsonObject admission = PairedAdmissionBody(plan, note, evidence);
            using JsonDocument document = JsonDocument.Parse(admission.ToJsonString());
            WriteOutcome admitted = WriteLocked(new RecordDraft("admission", issuer.Principal, document.RootElement,
                new RecordReference("device", plan.Record, written.Written!.Hash), At: evidence is null ? null : admittedAt), session.Load());
            if (!admitted.Ok)
            {
                session.Discard(RecordAuthor.Create(draft, [signer]));
                return (WriteOutcome.Fail(new Problem(admitted.Problem!.Code, $"Nothing was recorded: the device's admission was refused. {admitted.Problem.Message}", admitted.Problem.Findings)), admitted, null, null);
            }

            return (written, admitted, null, null);
        }
    }


    private (WriteOutcome Device, WriteOutcome? Admission, WriteOutcome? PresenceDevice, WriteOutcome? PresenceAdmission) PairDeviceWithPresence(PairingPlan plan, IReadOnlyList<string> profiles,
        PairingDevice device, string signature, PairingAuthority issuer, string note, PairingDevice? presence, string? presenceSignature)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(issuer);
        static (WriteOutcome, WriteOutcome?, WriteOutcome?, WriteOutcome?) Refused(string code, string message) => (WriteOutcome.Fail(new Problem(code, message, [])), null, null, null);
        if (plan.PresenceRecord is null || plan.Format < 2 || plan.PrincipalKind != "human")
            return Refused("refused", "This exchange offered no presence device: one is admitted only for a person's device, in an estate of record format 2 or later, when the device asked for it. Nothing was recorded.");
        if (presence is null || string.IsNullOrEmpty(presenceSignature))
            return Refused("refused", "A presence device comes with its key's signature of its record. Nothing was recorded.");
        if (!RecordSigning.IsPublicKey(device.PublicKey) || !RecordSigning.IsPublicKey(presence.PublicKey))
            return Refused("refused", "Each device presents a usable P-256 public key. Nothing was recorded.");
        if (string.Equals(device.PublicKey, presence.PublicKey, StringComparison.Ordinal))
            return Refused("refused", "The presence device is a second key; it never repeats the paired device's key. Nothing was recorded.");
        if (presence.Presence is not ("required" or "declared") || device.Presence is "required" or "declared")
            return Refused("refused", "The presence device states a presence requirement and the paired device that signs requests does not. Nothing was recorded.");
        DateTimeOffset admittedAt = PairingAttestation.EnrollmentTime();
        if (PairingPresenceRefusal(plan, device, admittedAt, out _) is { } requestRefusal)
            return (WriteOutcome.Fail(requestRefusal), null, null, null);
        if (PairingPresenceRefusal(plan, presence, admittedAt, out AndroidAttestationEvidence? evidence) is { } presenceRefusal)
            return (WriteOutcome.Fail(presenceRefusal), null, null, null);

        lock (gate)
        {
            EstateModel model = session.Load();
            if (PairingAuthorityRefusal(model, issuer) is string refusal)
            {
                return Refused("denied", refusal);
            }

            RecordDraft draft;
            RecordDraft presenceDraft;
            string hash;
            string presenceHash;
            try
            {
                DateTimeOffset at = ParseAt(plan.At) ?? DateTimeOffset.UtcNow;
                draft = DeviceRecords.Draft(plan.Principal, plan.Record, at, plan.Format,
                    PairedDeviceBody(plan, profiles, device, null));
                presenceDraft = DeviceRecords.Draft(plan.Principal, plan.PresenceRecord, at, plan.Format,
                    PairedDeviceBody(plan, profiles, presence, evidence));
                hash = DeviceRecords.Hash(draft);
                presenceHash = DeviceRecords.Hash(presenceDraft);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or CanonicalJsonException)
            {
                return Refused("refused", exception.Message);
            }

            // Both keys prove possession before anything is written. A signature alone does not prove presence.
            if (!RecordSigning.Verify(device.PublicKey, RecordSigning.Digest(hash), signature)
                || !RecordSigning.Verify(presence.PublicKey, RecordSigning.Digest(presenceHash), presenceSignature))
            {
                return Refused("refused", "A device's signature of its record does not verify with the key it presented; nothing was recorded.");
            }

            var records = new List<AuthoredRecord>();
            foreach ((RecordDraft deviceDraft, string deviceHash, string deviceSignature, string admissionNote, AndroidAttestationEvidence? attestation) in new[]
            {
                (draft, hash, signature, note, null),
                (presenceDraft, presenceHash, presenceSignature, note + $" It is the presence device of device {plan.Record}, a second key presented for record signing in the same exchange.", evidence),
            })
            {
                (AuthoredRecord? deviceRecord, Problem? deviceRefusal) = AuthorLocked(deviceDraft, model, [new PresignedSigner(deviceDraft.Id!, deviceHash, deviceSignature)]);
                if (deviceRecord is null)
                    return (WriteOutcome.Fail(deviceRefusal! with { Message = deviceRefusal.Message + " Nothing was recorded." }), null, null, null);
                using JsonDocument admission = JsonDocument.Parse(PairedAdmissionBody(plan, admissionNote, attestation).ToJsonString());
                (AuthoredRecord? admitted, Problem? admissionRefusal) = AuthorLocked(new RecordDraft("admission", issuer.Principal, admission.RootElement.Clone(),
                    new RecordReference("device", deviceDraft.Id!, deviceRecord.Envelope.ComputedHash), At: attestation is null ? null : admittedAt), model);
                if (admitted is null)
                    return (WriteOutcome.Fail(admissionRefusal! with { Message = "Nothing was recorded: a device's admission was refused. " + admissionRefusal.Message }), null, null, null);
                records.Add(deviceRecord);
                records.Add(admitted);
            }

            (IReadOnlyList<RecordWritten> stored, Problem? problem) = StoreTogetherLocked(records, "Record a paired device, its presence device and their admissions.", null);
            if (problem is not null)
            {
                Problem reported = stored.Count == 0 ? new Problem(problem.Code, "Nothing was recorded: " + problem.Message, problem.Findings)
                    : new Problem("reconcile-required", "Part of the pairing was stored before it stopped. Inspect the devices and revoke what should not be admitted; do not pair again with this code.", problem.Findings);
                return (WriteOutcome.Fail(reported), null, null, null);
            }

            return (WriteOutcome.Success(stored[0]), WriteOutcome.Success(stored[1]), WriteOutcome.Success(stored[2]), WriteOutcome.Success(stored[3]));
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ReconcileTask> Reconcile()
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            var all = new FindingList();
            foreach (Finding finding in model.Findings.Concat(ChecksWithBatches(model)))
            {
                all.Add(finding);
            }

            return EstateStatus.ReconcileTasks(all).Select(t => new ReconcileTask(t.Code, t.Location, t.Message)).ToList();
        }
    }

    /// <inheritdoc />
    public string RecoverInspect()
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return Recovery.Inspect(model, ChecksWithBatches(model));
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ObjectRow> Objects()
    {
        lock (gate)
        {
            return session.Objects.List().Select(h => new ObjectRow(h)).ToList();
        }
    }

    /// <inheritdoc />
    public (ObjectStored? Stored, Problem? Problem) ObjectPut(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.LongLength > EstateLayout.MaxObjectBytes)
        {
            return (null, new Problem("refused", $"{bytes.LongLength:N0} bytes exceeds the {EstateLayout.MaxObjectBytes:N0}-byte object limit; larger artifacts go to releases and are referenced by hash.", []));
        }

        lock (gate)
        {
            if (RequestDeviceRefusal(session.Load()) is Problem denied)
            {
                return (null, denied);
            }

            string hash = session.Objects.Put(bytes);
            return (new ObjectStored(hash, bytes.LongLength, session.Objects.Kind), null);
        }
    }

    /// <inheritdoc />
    public byte[]? ObjectGet(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        lock (gate)
        {
            return ContentHash.IsValid(hash) ? session.Objects.Read(hash) : null;
        }
    }

    /// <inheritdoc />
    public FindingsResponse ObjectsVerify()
    {
        lock (gate)
        {
            var findings = new FindingList();
            int verified = 0;
            foreach (string hash in session.Objects.List())
            {
                try
                {
                    session.Objects.Read(hash);
                    verified++;
                }
                catch (ObjectCorruptedException exception)
                {
                    findings.Error("objects.hash", hash, exception.Message);
                }
            }

            return ToFindings(findings, $"{verified} objects verified");
        }
    }

    /// <summary>Test seam: called after each upgrade stage a stopped run can leave behind (staged, recorded, manifest-temporary).</summary>
    internal static Action<string>? UpgradeStage { get; set; }

    // Writes beside the manifest and renames over it, so a stopped run leaves the old manifest or the new one, never part of one.
    private static void ReplaceManifest(string path, byte[] bytes)
    {
        string temporary = path + ".upgrading";
        File.Delete(temporary);
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        UpgradeStage?.Invoke("manifest-temporary");
        File.Move(temporary, path, overwrite: true);
    }

    private static void RestoreFiles(string root, IReadOnlyDictionary<string, byte[]?> previousContents, IReadOnlySet<string> createdDirectories)
    {
        foreach ((string relative, byte[]? bytes) in previousContents)
        {
            string full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (bytes is null)
            {
                File.Delete(full);
            }
            else
            {
                File.WriteAllBytes(full, bytes);
            }
        }

        foreach (string directory in createdDirectories.OrderByDescending(p => p.Length))
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
    }

    /// <summary>Authors, writes and validates a record about an existing record pinned to its exact hash.</summary>
    private WriteOutcome About(string type, string subjectType, string subjectId, string by, JsonElement body)
    {
        if (!Ulid.IsValid(by))
        {
            return Refuse("The authoring principal must be a ULID.");
        }

        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? subject = Latest(model, subjectId, subjectType);
            if (subject is null)
            {
                return NotFound($"No {subjectType} has id {subjectId}.");
            }

            return WriteLocked(new RecordDraft(type, by, body, subject.Reference), model);
        }
    }

    private WriteOutcome Write(RecordDraft draft, bool fenceHeldIntent = false)
    {
        lock (gate)
        {
            return WriteLocked(draft, session.Load(), fenceHeldIntent: fenceHeldIntent);
        }
    }

    /// <summary>Signs and judges the proposed state before publishing; no rejected record needs rollback. Caller holds the gate.</summary>
    private WriteOutcome WriteLocked(RecordDraft draft, EstateModel current, IReadOnlyList<IRecordSigner>? signers = null,
        bool fenceHeldIntent = false, PublicationObservationChecks? publicationObservation = null)
    {
        if (RequestDeviceRefusal(current) is Problem denied)
        {
            return WriteOutcome.Fail(denied);
        }

        // Check blocking unread records before a device signs or receives a signing plan.
        if (ActingRefusal.BeforeSigning(current, draft) is Problem unread)
        {
            return WriteOutcome.Fail(unread);
        }

        // From 0.9.2 (MCP-03): a request whose records only its device signs prepares or writes its one record with that device.
        if (requestDevice.Value is { Closed: false, Signing: { } signing } device)
        {
            // An act a closing precedes, in an estate that has adopted, needs a closing the request's device cannot sign with it (OPS-07).
            if (ClosingRequired(current, draft.Type, draft.Body, draft.Subject, draft.Supersedes) is { } closes) return Refuse(SignedElsewhereRefusal(closes));
            return signers is null
                ? DeviceSignedWriteLocked(draft, current, device, signing, publicationObservation)
                : Refuse("A device-signed request is signed by its own device only; this write signs on the runtime's machine, and nothing was written.");
        }

        if (RunMcpWriteProblem(current, draft, out _) is Problem scope) return WriteOutcome.Fail(scope);
        return WriteAuthoredLocked(draft, current, signers, fenceHeldIntent, publicationObservation);
    }

    /// <summary>Authors with the signers given, or this machine's for the author, then judges and stores. Caller holds the gate.</summary>
    private WriteOutcome WriteAuthoredLocked(RecordDraft draft, EstateModel current, IReadOnlyList<IRecordSigner>? signers,
        bool fenceHeldIntent = false, PublicationObservationChecks? publicationObservation = null)
    {
        if (RequestDeviceRefusal(current) is Problem denied)
        {
            return WriteOutcome.Fail(denied);
        }

        // Check blocking unread records before a presence prompt or a signature.
        if (ActingRefusal.BeforeSigning(current, draft) is Problem unread)
        {
            return WriteOutcome.Fail(unread);
        }

        // The judgments of this write read the objects the draft pins. They are stored with the record, and only then (FIX-201).
        using IDisposable? staged = session.Stage(draft.Objects);

        // A write outside an operator action states its own batch's presence prompts before the first (FIX-124): the record, and the
        // checkpoint or closing it carries. Inside an action, the action has stated them.
        using IDisposable? counted = presence.Counting ? null : presence.Action("Writing the " + draft.Type + " record", PresenceOfWrite(draft, current, signers));

        // A revision taking a role away is stored after a history checkpoint, or refused where it would make records fail
        // (design/signed-history.md § 8). A grant revision that needs a closing is stored after its closing instead, which is such a
        // checkpoint (OPS-07).
        if (!session.IsReadOnly && TakesRoleAway(draft, current) && ClosingRequired(current, draft.Type, draft.Body, draft.Subject, draft.Supersedes) is null)
        {
            return UnderWriteLock(() => StoreRemovalLocked(draft, signers), WriteOutcome.Fail);
        }

        (AuthoredRecord? record, Problem? problem) = AuthorCheckedLocked(draft, current, signers);
        if (record is null)
        {
            return WriteOutcome.Fail(problem!);
        }

        // In an estate that has adopted, a revocation, key rotation or narrowing grant revision is stored after its closing, in the same
        // batch, signed on this machine by one who may perform the act; a record signed elsewhere cannot carry one (design/signed-history.md § 8; OPS-07).
        if (ClosingRequired(current, record.Envelope.Type, record.Envelope.Body, record.Envelope.Subject, record.Envelope.Supersedes) is { } closes)
        {
            return signers is not null && signers.Any(s => s is PresignedSigner)
                ? Refuse(SignedElsewhereRefusal(closes))
                : UnderWriteLock(() => StoreWithClosingLocked(record, current, signers), WriteOutcome.Fail);
        }

        if (publicationObservation?.Confirm() is Problem confirmationChanged)
            return WriteOutcome.Fail(confirmationChanged);

        // A write that sets off a history checkpoint stores it in the same batch (design/signed-history.md § 9; OPS-07).
        string? trigger = TriggerOf(draft, current, signers);
        return UnderWriteLock(() =>
        {
            if (publicationObservation is not null)
            {
                current = session.JudgeAfresh().Model;
                if (RequestDeviceRefusal(current) is Problem changedRequest)
                    return WriteOutcome.Fail(changedRequest);
                if (ActingRefusal.BeforeSigning(current, draft) is Problem unreadNow)
                    return WriteOutcome.Fail(unreadNow);
                if (signers is null && (current.Manifest?.RecordFormat >= 3 || record.Envelope.Signatures.Count != 0)
                    && (HeldSigner(draft, current).Device is not string device || !record.Envelope.Signatures.Any(signature => signature.Device == device)))
                    return WriteOutcome.Fail(new("conflict", "The authorization of the device that signed the publication observation changed. Observe again.", []));
                if (publicationObservation.Check(current, record.Envelope) is Problem changedPublication)
                    return WriteOutcome.Fail(changedPublication);
            }

            return NamingFirstAuthorityLocked(draft, current, trigger is not null
                ? StoreWithCheckpointLocked(record, current, trigger, draft.By)
                : StoreAuthoredLocked(record, current, fenceHeldIntent));
        }, WriteOutcome.Fail);
    }

    /// <summary>
    /// Once the root operator's first device has admitted itself, names that admission in the manifest as the estate's first authority,
    /// beside the charter estate init named there, so that before the estate adopts history checkpoints no other self-admission displaces
    /// it, whatever date or id it states. Only an admission the estate now reads as its first authority is named, and a manifest that
    /// names one already is left as it is. A manifest that cannot be written leaves the admission stored as it is: the estate reads its
    /// only self-admission as its first authority, and the next upgrade names it. Caller holds the gate and the write lock.
    /// </summary>
    private WriteOutcome NamingFirstAuthorityLocked(RecordDraft draft, EstateModel current, WriteOutcome outcome)
    {
        if (outcome.Written is not { } written || draft.Type != "admission" || session.IsReadOnly || current.Manifest is not { FirstAuthority: null } ||
            current.RootOperator is not { } root || draft.By != root || SignatureChecks.FirstAuthority(current, root) is not null)
            return outcome;
        try
        {
            if (SignatureChecks.FirstAuthority(session.Load(), root)?.Id != written.Id) return outcome;
            string path = Path.Combine(session.Root, EstateLayout.ManifestPath);
            byte[] bytes = EstateFiles.ReadAllBytes(session.Root, EstateLayout.ManifestPath);
            byte[] named = EstateManifest.NamingFirstAuthority(bytes, written.Id);
            if (named.AsSpan().SequenceEqual(bytes)) return outcome;
            string temporary = path + ".naming";
            File.Delete(temporary);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(named);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            // The admission stands; the estate reads it as its only self-admission until the manifest names it.
        }

        return outcome;
    }

    /// <summary>
    /// Runs a write under the working tree's write lock (FIX-99), so that its judgment reads the files another writer stored before it
    /// and nothing changes them until it has stored its own; or the conflict naming the writer that kept the lock past the wait.
    /// </summary>
    private T UnderWriteLock<T>(Func<T> write, Func<Problem, T> busy)
    {
        if (EnterWriteLock(out WorkingTreeLock.Hold? hold) is Problem conflict) return busy(conflict);
        using (hold)
        {
            return write();
        }
    }

    /// <summary>
    /// Takes the working tree's write lock, or says which writer kept it past the wait. A read-only session takes none; its store
    /// refuses the write as before. Caller holds the gate.
    /// </summary>
    private Problem? EnterWriteLock(out WorkingTreeLock.Hold? hold)
    {
        hold = null;
        if (session.WriteLock is null) return null;
        try
        {
            hold = session.HoldWriteLock();
            return null;
        }
        catch (WorkingTreeLockException exception)
        {
            hold = null;
            return new Problem("conflict", exception.Message, []);
        }
    }

    /// <summary>Judges an authored record against the tree's current files and stores it with its companions. Caller holds the gate and the write lock.</summary>
    private WriteOutcome StoreAuthoredLocked(AuthoredRecord record, EstateModel current, bool fenceHeldIntent = false)
    {
        if (renderedCuts.TryGetValue(record.Envelope, out _) || GuardedEffectRevision(current, record.Envelope) is not null)
            current = session.Load();
        if (requestDevice.Value is { Closed: false } && RequestDeviceRefusal(session.Load()) is Problem denied)
            return WriteOutcome.Fail(denied);
        if (GuardedEffectRevision(current, record.Envelope) is { } stop && HeldEffectRevisionChanged(current, stop, record.Envelope))
            return WriteOutcome.Fail(new Problem("refused", StaleEffectRevision(record.Envelope), []));

        if (record.Envelope is { Type: "goal", Signatures.Count: > 0 } goal && HasFlowInstanceNames(goal))
        {
            current = session.Load();
            if (GoalInstanceNameStorageRefusal(current, goal) is Problem names) return WriteOutcome.Fail(names);
        }

        if (IsPerRunReconciliation(current, record.Envelope.Type, record.Envelope.By, record.Envelope.Body, record.Envelope.Supersedes)
            && PerRunReconciliationSignerProblem(session.Load(), record.Envelope, record.Envelope.Signatures.Select(signature => signature.Device)) is Problem listed)
            return WriteOutcome.Fail(listed);

        if (JudgeProposedLocked([record], out FindingList validationFindings) is Problem rejected)
        {
            return WriteOutcome.Fail(rejected);
        }

        if (PrepareWriteDocuments(current, [record], out DocumentChangePlan generated) is Problem documentRefusal)
            return WriteOutcome.Fail(WithValidationFindings(documentRefusal, validationFindings));
        BatchJournal? outputJournal = null;
        bool stored = false;

        try
        {
            if (!generated.Changes.IsEmpty || !generated.RetiredDirectories.IsEmpty)
            {
                GeneratedOutputStore.Validate(session.Root, generated.Changes);
                outputJournal = BatchJournal.Begin(session, "Store the record and its generated companions.", null, [record], generated.Changes, generated.RetiredDirectories);
            }
            StoreWithExposure(record, current, fenceHeldIntent);
            stored = true;
            if (outputJournal is not null)
            {
                GeneratedOutputStore.Apply(session.Root, generated.Changes, generated.RetiredDirectories, BeforePublishingDocuments);
                outputJournal.Close();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or CanonicalJsonException)
        {
            if (stored)
                return new WriteOutcome(new RecordWritten(record.RelativePath, record.Envelope.Id, record.Envelope.ComputedHash),
                    WithValidationFindings(new("reconcile-required", $"Record {record.Envelope.Id} was stored. Companion publication stopped; its batch journal retains the pending outputs. Reopen the estate or run docs regenerate to recover before retrying the change.", []), validationFindings));
            outputJournal?.Close();
            if (exception is ExposureWriteReceipts.WriteFailure or CutWriteRefusal) return Refused("refused", exception.Message);
            return Refused("refused", outputJournal is null ? exception.Message : "The prepared record and companion batch could not be stored; no record was written.");
        }

        return WriteOutcome.Success(new RecordWritten(record.RelativePath, record.Envelope.Id, record.Envelope.ComputedHash));

        WriteOutcome Refused(string code, string message) => WriteOutcome.Fail(WithValidationFindings(new(code, message, []), validationFindings));
    }

    /// <summary>Signs a record for its author, in the estate's format, without storing it; or says why it cannot be. Caller holds the gate.</summary>
    private (AuthoredRecord? Record, Problem? Problem) AuthorLocked(RecordDraft draft, EstateModel current, IReadOnlyList<IRecordSigner>? signers = null, bool scanContent = false,
        bool permitCheckedChangeInventory = false) => AuthorCheckedLocked(draft, current, signers, scanContent, permitCheckedChangeInventory: permitCheckedChangeInventory);

    private (AuthoredRecord? Record, Problem? Problem) AuthorCheckedLocked(RecordDraft draft, EstateModel current, IReadOnlyList<IRecordSigner>? signers, bool scanContent = true,
        bool batchReconciliation = false, bool permitCheckedChangeInventory = false, string? verifiedRemoteCutSigner = null)
    {
        RecordWriteRequirement? required = WriteRequirement(draft.Type, draft.Body);
        if (required is not null &&
            (!admittedDrafts.TryGetValue(draft, out RecordWriteRequirement? admitted) || !ReferenceEquals(required, admitted)))
            return (null, required.DedicatedActionRequired);
        if (!batchReconciliation && IsBatchLivenessObservation(draft.Type, draft.Body))
            return Refused("Use run reconcile to observe process liveness and prepare a batch reconciliation.");
        // Every record authorized on this machine passes the same unread-record check.
        if (ActingRefusal.BeforeSigning(current, draft) is Problem unread)
        {
            return (null, unread);
        }

        if (RefuseCheckedChangeRevision(current, draft, permitCheckedChangeInventory) is Problem conversion) return (null, conversion);
        if (ReleaseDispatchWriteRefusal(draft, current) is string releaseRefusal) return Refused(releaseRefusal);

        // From 0.9.2 (MCP-03): under device signing nothing on this machine signs. A record authored without signers is a candidate
        // only, which the store refuses; the one signer allowed is the requesting device's verified signature over its plan.
        if (requestDevice.Value is { Closed: false, Signing: { } signing } requesting)
        {
            if (signers is null)
            {
                signers = [];
            }
            else if (signers.Any(s => s is not PresignedSigner presigned || presigned.DeviceId != requesting.Device || presigned.Hash != signing.Authorized))
            {
                return Refused("A device-signed request is signed by its own device only; nothing on the runtime's machine signs its record.");
            }
        }

        if (PromptWriteRefusal(draft, current) is string promptRefusal) return Refused(promptRefusal);
        // From 0.9.4 (OPS-16): a decision naming an operator's act answers the current ask with the recommendation the act showed.
        if (ActWriteRefusal(draft, current) is string actRefusal) return Refused(actRefusal);
        // From 0.9.4 (OPS-22): a request pins only files the estate's objects hold.
        if (RequestFileRefusal(draft) is string fileRefusal) return Refused(fileRefusal);
        if (global::Vericairn.Records.Templates.TemplateRecords.AuthoringRefusal(current, draft.Type, draft.Body, draft.Subject, draft.By, draft.Supersedes) is { } templateRefusal)
            return Refused(templateRefusal);
        if (CommunicationWriteRefusal(draft, current) is string communicationRefusal)
        {
            return Refused(communicationRefusal);
        }

        // From 0.9.4 (ID-11): only the step's current holder acts, whatever time its record states, and only a person hands a held step on.
        if ((DisplacedWriteRefusal(draft, current) ?? AssignmentTakesNothingRefusal(draft, current)) is string displacedRefusal)
        {
            return Refused(displacedRefusal);
        }

        if (BlockedTermRefusal(draft, current) is string blockedRefusal) return Refused(blockedRefusal);
        // A history checkpoint follows every head of this copy and lists exactly what no head witnesses (design/signed-history.md § 5).
        if (draft.Type == "history-checkpoint" && global::Vericairn.Records.History.SignedHistory.AuthoringRefusal(current, draft.Body) is string historyRefusal)
            return Refused("Not written: " + historyRefusal);

        bool acknowledgesGitDeletion = draft.Type == "history-checkpoint" && HistoryCheckpointType.HasGitRemovals(draft.Body);
        if (acknowledgesGitDeletion && GitDeletionRefusal(current, draft.By, draft.Body, draft.Id ?? "") is { } gitRefusal)
            return Refused("Not written: " + gitRefusal);


        // A record is written in its estate's format, never in one this build does not write.
        if (draft.Format is null)
        {
            draft = draft with { Format = Math.Min(current.Manifest?.RecordFormat ?? session.Manifest.RecordFormat, RecordFormats.Current) };
        }

        if (draft.Format >= 3 && draft.Type == "release" && PolicyRecords.Text(draft.Body, "status") == "published"
            && draft.Supersedes is string candidateId && current.ById.GetValueOrDefault(candidateId) is { Type: "release" } candidate
            && !PolicyRecords.ReleaseMatchesProduct(current, candidate, draft.Subject?.Id))
            return Refused("Publication keeps the accepted candidate's product.");

        string? statedRevisionAt = null;
        // A successor is never older than the record it supersedes, even when clocks or fast scripts put them in the same second.
        if (draft.Supersedes is not null && current.ById.TryGetValue(draft.Supersedes, out RecordEnvelope? predecessor) && (draft.At ?? DateTimeOffset.UtcNow) < predecessor.AtTime)
        {
            if (draft.Type == "work-order" && draft.At is { } stated)
                statedRevisionAt = RecordParser.FormatTimestamp(stated);
            draft = draft with { At = predecessor.AtTime };
        }

        if (signers is null || signers.Any(signer => signer is not PresignedSigner))
            draft = WithPerRunReconciliationBasis(current, draft);

        string? cutSigner = null;
        if (RenderedCutReview is not null && CanCarryCut(current, draft) && requestDevice.Value is not { Closed: false }
            && mcpRequest.Value is not { Closed: false } && runMcpTicket.Value is null)
        {
            IRecordSigner? held = signers is { Count: 1 } ? signers[0] : null;
            if (signers is null) _ = ResolveSigner(current, draft, out held);
            if (held is StoreSigner { Custody: SecureEnclaveCustody.Kind } && NeedsPresence(held, draft, current)
                && CanRenderOn(current, held.DeviceId, draft.By, remote: false)) cutSigner = held.DeviceId;
        }

        if (deviceRenderedCut.Value is { } acknowledged && signers is { Count: 1 } && signers[0] is PresignedSigner
            && signers[0].DeviceId == acknowledged.Device && RecordedCutHash(draft) == acknowledged.Hash)
            verifiedRemoteCutSigner = acknowledged.Device;
        bool remoteCut = verifiedRemoteCutSigner is not null;
        bool cutEligible = remoteCut ? CanRenderOn(current, verifiedRemoteCutSigner!, draft.By, remote: true) : cutSigner is not null;
        (RecordDraft renderedDraft, CutRendering? cut, Problem? cutProblem) = RenderCutDraft(current, draft,
            eligible: cutEligible, remote: remoteCut);
        if (cutProblem is not null) return (null, cutProblem);
        draft = renderedDraft;

        AuthoredRecord unsigned;
        try
        {
            unsigned = RecordAuthor.Create(draft);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or CanonicalJsonException)
        {
            return Refused(exception.Message);
        }

        // Authoring assigns the identifier used to break time ties. Check the caller's stated time even if predecessor dating
        // moved the record forward, and refuse before the device is asked to sign.
        if (WorkOrderRevisionTimeRefusal(current, unsigned.Envelope, statedAt: statedRevisionAt) is { } backdated)
            return (null, backdated);

        // FIX-158: a single-record write checks its own bytes before signing. Batch writes scan the signed bytes under the
        // write lock, where the refusal includes findings for every affected record.
        if (CheckRecordBody(current, unsigned, scanContent) is Problem rejected)
        {
            if (rejected.Findings.Any(finding => finding.Code == "operator-request.instructions")
                && InstructionClosureProblem(current, unsigned.Envelope) is string problem
                && problem != InstructionReviewUpgrade.IncompleteMessage)
                return (null, RefuseInstructionRequest(unsigned, problem));
            return (null, rejected);
        }

        if (CutBasisProblem(current, unsigned.Envelope) is { } invalidCutBasis) return (null, invalidCutBasis);

        if (signers is null)
        {
            string? refusal = ResolveSigner(current, draft, out IRecordSigner? signer, out Problem? presenceRequired);
            if (presenceRequired is not null)
            {
                return (null, presenceRequired);
            }

            if (refusal is not null)
            {
                return Refused(refusal);
            }

            if (signer is null && RevisesInstructionInventory(draft))
                return (null, InstructionInventoryPresenceRefusal());

            signers = signer is null ? [] : [signer];
        }
        else
        {
            foreach (IRecordSigner signer in signers)
            {
                if (RecordPresenceRefusal(current, draft, signer.DeviceId) is Problem presenceRequired)
                    return (null, presenceRequired);
            }
        }

        if (requestDevice.Value is { RequireUnattendedSigner: true } request
            && signers.Any(signer => NeedsPresence(signer, draft, current)))
        {
            return Refused($"A request from device {request.Device} over the local network cannot ask the runtime's presence device to sign.");
        }

        if (acknowledgesGitDeletion && !signers.Any(signer => NeedsPresence(signer, draft, current)))
            return Refused("Not written: a Git deletion acknowledgment requires the root operator's presence at signing on this machine.");

        if (required is not null && signers.Count == 0) return (null, required.SigningDeviceRequired);
        if (signers.Count == 0) return (unsigned, null);
        if (PerRunReconciliationSignerProblem(current, unsigned.Envelope, signers.Select(signer => signer.DeviceId)) is Problem listed)
            return (null, listed);
        draft = draft with { At = unsigned.Envelope.AtTime, Id = unsigned.Envelope.Id };
        RenderedCut? reviewed = null;
        if (cut is not null && cutSigner is not null && signers.Count == 1 && signers[0].DeviceId == cutSigner)
        {
            if (RenderedCutReview?.Invoke(cutSigner, CutRenderingJson.Serialize(cut.Document)) != true)
                return Refused("The signer did not approve the runtime's exact rendering.");
            reviewed = new(cutSigner, cut.Hash);
        }
        else if (deviceRenderedCut.Value is { } prepared && signers.Count == 1
            && signers[0] is PresignedSigner && signers[0].DeviceId == prepared.Device && RecordedCutHash(draft) == prepared.Hash)
        {
            reviewed = prepared;
        }

        // A signing failure is described by its kind and type, never by its message, which may name a path on this machine and reaches
        // refusals and a checkpoint's skip reason. The record's own refusals name its fields and values, and keep their message, as does
        // a presigned signature's, which is fixed text.
        // A key that needs its owner's presence is counted and named at this boundary (FIX-124).
        RecordDraft signed = draft;
        List<IRecordSigner> watched = [.. signers.Select(s => s is PresignedSigner ? s : new WatchedSigner(s, this, signed, current))];
        try
        {
            BeforeSigningRecord?.Invoke();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or CanonicalJsonException)
        {
            return Refused(SigningFailure(exception));
        }

        try
        {
            AuthoredRecord authored = RecordAuthor.Create(draft, watched);
            if (RevisesInstructionInventory(draft)
                && !SignatureChecks.SignedWithHumanPresence(current, authored.Envelope, device => ReportedPresence(current, device)))
                return (null, InstructionInventoryPresenceRefusal());

            if (reviewed is not null) renderedCuts.Add(authored.Envelope, reviewed);
            if (required is not null) admittedWrites.Add(authored, required);
            return (authored, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or CanonicalJsonException)
        {
            return Refused(watched.Any(s => s is WatchedSigner { Failed: true }) ? SigningFailure(exception) : exception.Message);
        }

        static (AuthoredRecord?, Problem?) Refused(string message) => (null, new Problem("refused", message, []));
    }

    private static Problem? WorkOrderRevisionTimeRefusal(EstateModel model, RecordEnvelope revision, EstateModel? recorded = null, string? statedAt = null)
    {
        if (revision.Type != "work-order" || revision.Supersedes is not { } prior ||
            model.ById.GetValueOrDefault(prior) is not { Type: "work-order" } predecessor ||
            WorkOrderRevisions.SameContent(revision, predecessor))
            return null;

        recorded ??= model;
        string at = statedAt ?? revision.At;
        IReadOnlyList<string> chain = model.Chain(predecessor);
        bool revisesMilestone = EstateModel.BodyString(predecessor, "kind") == "milestone"
            && EstateModel.BodyString(revision, "kind") == "milestone";
        // A result's acceptance does not settle a milestone. An ordinary order on either side of a kind change can inherit it.
        IEnumerable<string> subjects = revisesMilestone
            ? chain
            : chain.Concat(EstateStatus.Results(recorded, chain).Select(result => result.Id));
        // Replacement changes the standing judgment. Its recorded position still bounds new content revisions.
        RecordEnvelope? acceptance = subjects.SelectMany(id => recorded.About(id, "acceptance"))
            .Where(record => GoalRules.Before(at, revision.Id, record))
            .OrderByDescending(record => record.At, StringComparer.Ordinal).ThenByDescending(record => record.Id, StringComparer.Ordinal).FirstOrDefault();
        if (acceptance is null) return null;

        string message = $"Not written: this work order's content revision at {at} precedes acceptance {acceptance.Id} at {acceptance.At} in record order. Record the revision after that acceptance.";
        return new Problem("refused", message, [new("error", "work-order.revision-before-acceptance", revision.ExpectedPath, message)]);
    }

    private static Problem? CheckRecordBody(EstateModel model, AuthoredRecord record, bool scanContent)
    {
        FindingList findings = EstateLoader.CheckRecordBody(model, record.Envelope,
            scanContent ? record.RelativePath : null, scanContent ? record.Bytes : null);

        // These two rules warn on stored records and reject a new one. Both depend only on the proposed record.
        RecordEnvelope proposed = record.Envelope;
        Finding? authoredWarning = proposed.Type switch
        {
            "decision" => DecisionType.RecordTimeFinding(EstateModel.BodyString(proposed, "decidedAt"), proposed.At, record.RelativePath),
            "result" => ResultType.OutputSchemeFinding(proposed, record.RelativePath),
            _ => null,
        };
        if (authoredWarning is not null) findings.Add(authoredWarning with { Severity = Severity.Error });
        return findings.HasErrors
            ? new Problem("rejected", $"Not written: the estate would be invalid with this record ({findings.Errors} {(findings.Errors == 1 ? "error" : "errors")}).", ToFindings(findings, "rejected").Findings)
            : null;
    }

    /// <summary>
    /// A signing failure by its kind and exception type, without its message, which may name a path on this machine; from 0.9.5 (FIX-169)
    /// the refusal of a Secure Enclave helper this command line does not sign through is shown whole, since it names only versions and the
    /// remedy.
    /// </summary>
    private static string SigningFailure(Exception exception) => exception is EnclaveHelperMismatchException mismatch
        ? "The record could not be signed on this machine. " + mismatch.Message
        : "The record could not be signed on this machine (" + (exception switch
    {
        UnauthorizedAccessException => "access to the signing key was denied",
        IOException => "the signing key could not be read",
        _ => "the device's key store refused to sign",
    }) + ", " + exception.GetType().Name + ").";

    // An estate policy's blocked terms stay out of authored records. A revision is refused only for an occurrence its
    // predecessor did not already hold, so automatic revisions of older records keep working.
    private static string? BlockedTermRefusal(RecordDraft draft, EstateModel current)
    {
        ImmutableArray<string> terms = BlockedTerms.In(current, DateTimeOffset.UtcNow);
        if (terms.IsEmpty) return null;
        JsonElement? predecessor = draft.Supersedes is string prior && current.ById.TryGetValue(prior, out RecordEnvelope? former) ? former.Body : null;
        return BlockedTerms.IntroducedInRecord(terms, draft.Type, draft.Body, predecessor) is string term
            ? BlockedTerms.Refusal($"This {draft.Type} record", term) : null;
    }

    /// <summary>A test hook at the actual signing boundary; availability checks never enter it.</summary>
    internal Action? BeforeSigningRecord { get; set; }

    /// <summary>A test's hook, called before each record a batch stores: a test throws from it to stop a batch between its records.</summary>
    internal Action<AuthoredRecord>? BeforeStoringTogether { get; set; }

    /// <summary>A test's hook at the validation boundary, for observing publication and injecting a failed judgment.</summary>
    internal Action<IReadOnlyList<AuthoredRecord>>? BeforeValidatingRecords { get; set; }

    /// <summary>A test hook between prepared output publications; recovery never relies on it.</summary>
    internal Action<string>? BeforePublishingDocuments { get; set; }

    /// <summary>
    /// Stores records that only hold together, such as routing's assignment of a step and the run intent or the ask that carries it.
    /// The estate is judged with all of them, their content checks included, before any is stored, so none is stored when any would
    /// make it invalid. The store is not atomic: a journal naming the batch is written on this machine before the first record and
    /// removed after the last, so a batch that stops part-way, by a failure or a crash, stays a reconcile task naming what was stored,
    /// and none of its records is ever removed. A store that fails part-way returns what it stored with the problem. Caller holds the gate.
    /// </summary>
    private (IReadOnlyList<RecordWritten> Written, Problem? Problem) StoreTogetherLocked(IReadOnlyList<AuthoredRecord> records, string purpose, string? workOrder)
        => StoreTogetherLocked(records, purpose, workOrder, null);

    private (IReadOnlyList<RecordWritten> Written, Problem? Problem) StoreTogetherLocked(IReadOnlyList<AuthoredRecord> records, string purpose, string? workOrder,
        Func<EstateModel, Problem?>? precondition, IReadOnlyList<DocumentOutputChange>? additionalOutputs = null, bool permitCheckedChangeInventory = false) =>
        UnderWriteLock(() => StoreTogetherUnderLock(records, purpose, workOrder, precondition, additionalOutputs, permitCheckedChangeInventory: permitCheckedChangeInventory), problem => ((IReadOnlyList<RecordWritten>)[], (Problem?)problem));

    private (IReadOnlyList<RecordWritten> Written, Problem? Problem) StoreTogetherUnderLock(IReadOnlyList<AuthoredRecord> records, string purpose, string? workOrder,
        Func<EstateModel, Problem?>? precondition, IReadOnlyList<DocumentOutputChange>? additionalOutputs, bool permitCheckedChangeForks = false,
        bool permitCheckedChangeInventory = false)
    {
        EstateModel current = session.Load();
        if (RequestDeviceRefusal(current) is Problem denied)
        {
            return ([], denied);
        }

        foreach (AuthoredRecord record in records)
        {
            if (GoalInstanceNameStorageRefusal(current, record.Envelope) is Problem names) return ([], names);
            if (PerRunReconciliationSignerProblem(current, record.Envelope, record.Envelope.Signatures.Select(signature => signature.Device)) is Problem listed)
                return ([], listed);
        }

        if (JudgeProposedLocked(records, out FindingList validationFindings, permitCheckedChangeForks, permitCheckedChangeInventory) is Problem rejected)
        {
            return ([], rejected);
        }

        if (PrepareWriteDocuments(current, records, out DocumentChangePlan generated) is Problem documentRefusal)
            return ([], WithValidationFindings(documentRefusal, validationFindings));

        if (additionalOutputs is not null)
        {
            if (generated.Changes.Concat(additionalOutputs).Select(o => o.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != generated.Changes.Length + additionalOutputs.Count)
                return ([], StorageProblem("refused", "Prepared document outputs overlap."));
            generated = generated with { Changes = [.. generated.Changes, .. additionalOutputs] };
        }

        // Recheck displayed evidence after signing, validation and generation, before even a batch journal is stored.
        string recheck = "rechecking the write precondition";
        string location = EstateLayout.RecordsDirectory;
        try
        {
            if (precondition?.Invoke(session.Load()) is Problem changed) return ([], WithValidationFindings(changed, validationFindings));

            recheck = "rechecking the signed cut";
            if (records.Any(record => renderedCuts.TryGetValue(record.Envelope, out _)))
            {
                EstateModel renderingModel = current;
                foreach (AuthoredRecord record in records)
                {
                    location = record.RelativePath;
                    if (renderedCuts.TryGetValue(record.Envelope, out RenderedCut? rendered)
                        && CurrentCutProblem(renderingModel, CutRendering.DraftOf(record.Envelope), rendered) is { } stale)
                        return ([], WithValidationFindings(stale, validationFindings));
                    renderingModel = ProjectRevision(renderingModel, record.Envelope);
                }
            }
        }
        catch (Exception exception) when (IsValidationInterruption(exception))
        {
            return ([], WithValidationFindings(InterruptedValidation(exception, recheck, location), validationFindings));
        }

        BatchJournal journal;
        try
        {
            GeneratedOutputStore.Validate(session.Root, generated.Changes);
            journal = BatchJournal.Begin(session, purpose, workOrder, records, generated.Changes, generated.RetiredDirectories);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ([], StorageProblem("refused", $"Not written: the journal of the batch could not be written on this machine ({FailureKind(exception)})."));
        }

        var written = new List<RecordWritten>();
        foreach (AuthoredRecord record in records)
        {
            try
            {
                if (written.Count > 0 && (renderedCuts.TryGetValue(record.Envelope, out _) || record.Envelope is { Type: "operation", Supersedes: not null }))
                    current = session.Load();
                BeforeStoringTogether?.Invoke(record);
                StoreWithExposure(record, current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A batch that stored nothing leaves nothing to report; one that stored part keeps its journal, a reconcile task.
                if (written.Count == 0)
                {
                    journal.Close();
                }

                if (exception is ExposureWriteReceipts.WriteFailure or CutWriteRefusal)
                    return (written, StorageProblem("refused", exception.Message));

                // Described by its kind and type, never by its message, which may name a path on this machine and reaches skip reasons.
                return (written, StorageProblem("refused", $"Not written: {record.Envelope.Type} record {record.Envelope.Id} could not be stored ({FailureKind(exception)})."));
            }

            written.Add(new RecordWritten(record.RelativePath, record.Envelope.Id, record.Envelope.ComputedHash));
            if (written.Count < records.Count && record.Envelope.Type == "operation"
                && EstateModel.BodyString(record.Envelope, "action") == "agent-run")
            {
                try { current = session.Load(); }
                catch (Exception exception) when (IsValidationInterruption(exception))
                {
                    Problem interrupted = InterruptedValidation(exception, "reading the stored run before its companion records", record.RelativePath);
                    return (written, WithValidationFindings(interrupted with
                    {
                        Code = "reconcile-required",
                        Message = "The run intent was stored, but the estate could not be read for its remaining records. Inspect the batch journal before retrying.",
                    }, validationFindings));
                }
            }
        }

        try
        {
            GeneratedOutputStore.Apply(session.Root, generated.Changes, generated.RetiredDirectories, BeforePublishingDocuments);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (written, StorageProblem("reconcile-required", "The records were stored, but companion publication stopped. Their batch journal retains the pending outputs for recovery; do not repeat the record writes."));
        }
        journal.Close();
        return (written, null);

        Problem StorageProblem(string code, string message) => WithValidationFindings(new(code, message, []), validationFindings);
    }

    private Problem? PrepareWriteDocuments(EstateModel current, IReadOnlyList<AuthoredRecord> records, out DocumentChangePlan generated)
    {
        try
        {
            generated = PrepareDocuments(current, records);
            return generated.Status == DocumentGenerationStatus.Success
                ? null
                : new("generated-refused", "Not written: " + string.Join(" ", generated.Problems), []);
        }
        catch (Exception exception) when (IsValidationInterruption(exception))
        {
            generated = new(DocumentGenerationStatus.Error, [], [], []);
            return InterruptedValidation(exception, "preparing generated companions", EstateLayout.RecordsDirectory);
        }
    }

    /// <summary>A storage failure by its kind and exception type, without its message, which may name a path on this machine.</summary>
    private static string FailureKind(Exception exception) => (exception switch
    {
        UnauthorizedAccessException => "access to the file was denied",
        IOException => "the file system refused the write",
        _ => "the estate's store refused the write",
    }) + ", " + exception.GetType().Name;

    /// <summary>When the estate is opened, judges the batches this machine left unfinished: those that no longer matter are forgotten.</summary>
    private void JudgeInterruptedBatches()
    {
        lock (gate)
        {
            BatchJournal.ReadResult read = BatchJournal.All(session);
            if (read.Journals.Count > 0 || read.Unreadable.Count > 0)
            {
                InterruptedBatches(session.Load(), read);
            }
        }
    }

    /// <summary>
    /// The estate's checks with this machine's interrupted batches among them, and from 0.9.3 the settled operator-action trails this
    /// clone holds uncommitted (FIX-126), as status, the estate check, reconcile and inspect show them. Caller holds the gate.
    /// </summary>
    private FindingList ChecksWithBatches(EstateModel model, bool forView = false, bool trusted = false)
    {
        FindingList checks = forView ? SharedViewRepositoryChecks(model, trusted) : RepositoryChecks(model);
        foreach (Finding finding in InterruptedBatches(model))
        {
            checks.Add(finding);
        }

        foreach (Finding finding in UncommittedTrails(model))
        {
            checks.Add(finding);
        }

        return checks;
    }

    // Each pass is counted in the runtime's context (FIX-152), so a test shows how many a command runs.
    private FindingList RepositoryChecks(EstateModel model, bool forView = false, bool trusted = false,
        Dictionary<string, EstateSession.ReplayedRecordContent>? replayed = null)
    {
        using IDisposable stage = ClientOperationActivity.Stage("running the repository checks (the working tree walk and the writing scan)");
        session.Judgments.CheckedRepository();
        IReadOnlySet<string>? ignored = Providers.Source("git")?.IgnoredEstateEntries(model.Root);
        Action<Action>? stagePublication = activeView is { } view ? view.Stage : null;
        return session.CheckRepository(model, ignored, forView, trusted, stagePublication, replayed);
    }

    /// <summary>
    /// The batches this machine began storing and did not finish, each a warning of code batch.incomplete, a reconcile task naming what
    /// was stored and what was not. A journal no longer matters, and is removed, when its batch was stored whole or not at all, when
    /// its stored assignment is carried after all by the record it was routed with, or when its step is held again or no longer
    /// planned. Removing a journal removes no record. Caller holds the gate.
    /// </summary>
    private FindingList InterruptedBatches(EstateModel model, BatchJournal.ReadResult? read = null)
    {
        read ??= BatchJournal.All(session);
        FindingList findings = UnreadableBatches(read);
        foreach (BatchJournal journal in read.Journals)
        {
            if (RecoveryBatchCompleted(model, journal) && (!journal.HasOutputs || GeneratedOutputStore.Complete(session.Root, journal)))
            {
                journal.Close();
                continue;
            }
            if (journal.HasOutputs)
            {
                if (GeneratedOutputStore.Recover(session, journal, model)) continue;
                findings.Add(IncompleteOutputBatch(model, journal));
                continue;
            }
            List<BatchJournal.Entry> stored = [.. journal.Records.Where(r => model.ById.ContainsKey(r.Id))];
            List<BatchJournal.Entry> missing = [.. journal.Records.Where(r => !model.ById.ContainsKey(r.Id))];
            RecordEnvelope? order = journal.WorkOrder is string id && model.ById.TryGetValue(id, out RecordEnvelope? named) && named.Type == "work-order" ? model.Latest(named) : null;
            string status = order is null ? "planned" : EstateStatus.WorkItems(model).FirstOrDefault(i => i.Id == order.Id)?.Status ?? "planned";
            bool routing = journal.Records.Any(r => r.Type == "assignment");
            // A run's work order holds its steps one by one: the batch is moot once its own step is held again.
            FlowRuns.StepRef? flowStep = stored.Where(r => r.Type == "assignment").Select(r => FlowRuns.StepOf(model.ById[r.Id])).FirstOrDefault(s => s is not null);
            // A record stored without the history checkpoint its trigger wrote with it needs nothing more: the next checkpoint witnesses it.
            // Two such checkpoints carry more, and keep the task only until what they carried holds another way, since the journal keeps
            // ids alone and the checkpoint cannot be stored again: a birth adoption, until the estate has adopted, and the checkpoint of a
            // charter revision anchoring the unsigned records that counted before it, until none is left unanchored. A closing stored
            // without its act closes all the same and keeps the task while it counts, acts and no act follows it: the act written again
            // follows it alone, with a new id, so the task ends once an act follows the closing (OPS-07). A key's closing is followed as
            // well by its device's revocation or a closing of its device, since no rotation of the closed key can be written after them.
            // Nor does a checkpoint stored without the principal revision it was written before, a role's removal in an estate that wrote
            // a plain checkpoint before it: it witnesses only what was there, and the revision written again is preceded by a checkpoint of
            // its own. A role closing stored so (ID-14) is a closing like the others above.
            bool checkpointOnly = missing.All(r => r.Type == "history-checkpoint");
            bool adoptionMissing = checkpointOnly && stored.Any(r => r.Type == "admission") && !global::Vericairn.Records.History.SignedHistory.Adopted(model);
            bool anchorsMissing = checkpointOnly && stored.Any(r => r.Type == "estate") && model.Findings.Any(f => f.Code == "history.unanchored");
            bool closingAlone = stored.Count > 0 && stored.All(r => r.Type == "history-checkpoint") && missing.All(r => r.Type is "admission" or "device" or "authority" or "principal");
            global::Vericairn.Records.Estate.Closing? unfollowed = closingAlone
                ? model.Trust.Closings.FirstOrDefault(c => stored.Any(s => s.Id == c.Record.Id) && model.Counts(c.Record) && !model.Trust.Followed(c)) : null;
            // A role closing stored without its removal (ID-14) closes all the same, and keeps the task as any other closing does.
            bool removalAlone = stored.Count > 0 && stored.All(r => r.Type == "history-checkpoint") && missing.All(r => r.Type == "principal") && unfollowed is null;
            bool moot = stored.Count == 0 || missing.Count == 0 || checkpointOnly && !adoptionMissing && !anchorsMissing || closingAlone && unfollowed is null || removalAlone || (routing &&
                (stored.All(r => r.Type != "assignment" || !Routing.Stranded(model, model.ById[r.Id]))
                 || (order is not null && (Routing.Assignments(model, order, flowStep).Count > 0 || (flowStep is null && status != "planned")))));
            if (moot)
            {
                journal.Close();
                continue;
            }

            string step = order is null ? "its step" : $"the step of work order {EstateModel.BodyString(order, "key") ?? order.Id}";
            string consequence = routing
                ? $"The stored assignment holds nothing of {step} without the record it was routed with, so routing takes the step again; nothing stored is removed, and this task ends once the step is held again or is no longer planned."
                : adoptionMissing
                ? "The estate's adoption at birth was not stored, so it has not adopted history checkpoints: the root operator reads vericairn estate checkpoint --adopt --check and adopts with vericairn estate checkpoint --adopt --expect-plan <plan> --by <root operator>. This task ends once the estate has adopted."
                : anchorsMissing
                ? "The checkpoint anchoring the unsigned records that counted before the charter revision was not stored, so they count for nothing (history.unanchored): the root operator or a person holding administer anchors each, after reading it, in a checkpoint's anchored list (records new history-checkpoint). This task ends once no unsigned record is left unanchored."
                : unfollowed is not null
                ? Unfollowed(unfollowed)
                : IncompleteBatchConsequence;
            findings.Add(IncompleteBatch(journal, stored, missing, consequence));
        }

        return findings;

        // How a closing stored without its act is settled: the act written again by its author, or, for a key, its device revoked instead.
        static string Unfollowed(global::Vericairn.Records.Estate.Closing closing)
        {
            string again = $"Closing {closing.Record.Id} closes {closing.Kind} {closing.Target} all the same, and the {Act(closing.Kind)} it precedes was not stored (history.closing-unfollowed). Write the {Act(closing.Kind)} again as {closing.Record.By}, with the same command: it uses the stored closing and is written after it, alone, with no new closing.";
            return closing.Kind == "key"
                ? $"{again} Or revoke device {closing.Identity} instead, with vericairn devices revoke, as an operator or a person holding administer: the revocation retires the closed key with its device. This task ends once the rotation follows the closing, or the device's revocation or closing does."
                : $"{again} This task ends once an act follows the closing.";
        }
    }

    private const string IncompleteBatchConsequence =
        "Reconcile the missing records from the stored evidence; nothing stored is removed, and the task remains until the batch is complete.";

    private static Finding IncompleteBatch(BatchJournal journal, IReadOnlyList<BatchJournal.Entry> stored, IReadOnlyList<BatchJournal.Entry> missing,
        string consequence = IncompleteBatchConsequence)
    {
        string location = stored.Count == 0 ? "batch-journal:" + journal.Id : stored[0].Path;
        return new Finding(Severity.Warning, "batch.incomplete", location,
            $"A batch this machine began at {journal.StartedAt} stopped part-way: {journal.Purpose}. Stored: {Listed(stored)}. Not stored: {Listed(missing)}. {consequence}");

        static string Listed(IReadOnlyList<BatchJournal.Entry> entries) =>
            entries.Count == 0 ? "none" : string.Join(", ", entries.Select(entry => $"{entry.Type} {entry.Id}"));
    }

    private static Finding IncompleteOutputBatch(EstateModel model, BatchJournal journal)
    {
        string stored = string.Join(", ", journal.Records.Where(entry => model.ById.ContainsKey(entry.Id)).Select(entry => $"{entry.Type} {entry.Id}"));
        return new Finding(Severity.Error, "batch.outputs-incomplete", "batch-journal:" + journal.Id,
            "A generated batch remains incomplete. Stored records: " + (stored.Length == 0 ? "none" : stored)
            + ". Its prepared outputs are retained for recovery; no record is rolled back and no unverified output is pruned.");
    }

    internal static Problem? AttentionWithdrawalBatchRefusal(EstateModel model, BatchJournal.ReadResult read)
    {
        FindingList findings = UnreadableBatches(read);
        foreach (BatchJournal journal in read.Journals)
        {
            BatchJournal.Entry[] missing = journal.Records.Where(entry => !model.ById.ContainsKey(entry.Id)).ToArray();
            if (!missing.Any(entry => entry.Type == "ask")) continue;
            findings.Add(journal.HasOutputs ? IncompleteOutputBatch(model, journal)
                : IncompleteBatch(journal, journal.Records.Where(entry => model.ById.ContainsKey(entry.Id)).ToArray(), missing));
        }

        return findings.Count == 0 ? null : new Problem("reconcile-required",
            "Not written: outstanding batch journals require local reconciliation before withdrawing process attention asks.",
            ToFindings(findings, "reconcile-required").Findings);
    }

    private static FindingList UnreadableBatches(BatchJournal.ReadResult read)
    {
        var findings = new FindingList();
        foreach (BatchJournal.UnreadableJournal journal in read.Unreadable)
        {
            findings.Warning("batch.unreadable", journal.Id, $"{journal.Reason} Its file is kept; the batch's effects cannot be judged. All further record writes through this runtime, single or grouped, wait for local reconciliation. Restore readable journal data or have the operator inspect the stored records and preserve the damaged journal outside the batches directory before retrying.");
        }

        return findings;
    }

    internal static Problem? UnreadableBatchRefusal(BatchJournal.ReadResult read)
    {
        if (read.Unreadable.Count == 0) return null;
        return new Problem("reconcile-required", "Not written: unreadable batch journals require local reconciliation before further record writes.",
            ToFindings(UnreadableBatches(read), "reconcile-required").Findings);
    }

    /// <summary>
    /// The common single and batch admission boundary. Unknown journal contents could name any records, so both paths wait. The
    /// proposed model and its content are judged under the caller's instance gate, which stays held until commit; this is not a
    /// transaction with other service instances or processes, nor a snapshot of externally edited files.
    /// </summary>
    private Problem? JudgeProposedLocked(IReadOnlyList<AuthoredRecord> records, bool permitCheckedChangeForks = false,
        bool permitCheckedChangeInventory = false, bool runWriteJudgments = true) =>
        JudgeProposedLocked(records, out _, permitCheckedChangeForks, permitCheckedChangeInventory, runWriteJudgments);

    private Problem? JudgeProposedLocked(IReadOnlyList<AuthoredRecord> records, out FindingList findings, bool permitCheckedChangeForks = false,
        bool permitCheckedChangeInventory = false, bool runWriteJudgments = true)
    {
        var relevant = new FindingList();
        findings = relevant;
        if (RuntimeRecordStoreRefusal(records) is Problem runtimeOnly) return runtimeOnly;
        // Every store judges its records here first: under device signing only the requesting device's signed record passes.
        if (DeviceSignedStoreRefusal(records) is Problem unsigned)
        {
            return unsigned;
        }

        Problem? interrupted = null;
        try
        {
            BatchJournal.ReadResult batches = BatchJournal.All(session);
            if (UnreadableBatchRefusal(batches) is { } unreadable) return unreadable;
            foreach (BatchJournal journal in batches.Journals.Where(j => j.HasOutputs))
            {
                Validate("checking earlier generated batches", "batch-journal:" + journal.Id, () =>
                {
                    EstateModel loaded = session.Load();
                    if (!GeneratedOutputStore.Recover(session, journal, loaded)) relevant.Add(IncompleteOutputBatch(loaded, journal));
                });
            }

            if (relevant.Count > 0)
                return WithValidationFindings(new Problem("reconcile-required",
                    "Not written: a prior generated batch has unresolved outputs. Recover its original records and outputs before another write.", []), relevant);

            BeforeValidatingRecords?.Invoke(records);
            EstateModel? current = null;
            var recoveryRemovals = new List<RecordEnvelope>();
            foreach (RecordEnvelope record in records.Select(authored => authored.Envelope))
            {
                var draft = new RecordDraft(record.Type, record.By, record.Body, record.Subject, record.Supersedes);
                if (record.Type is "product" or "operation" or "migration" or "operator-request" or "reconciliation")
                {
                    current ??= session.Load();
                    if (record.Type == "product" && permitCheckedChangeInventory && IsRecoveryRemovalDraft(current, draft))
                        recoveryRemovals.Add(record);
                    else if (record.Type == "product" && CheckedChangeUpgrade.RefuseStore(current, record) is string conversion)
                        return CheckedChangeConversionProblem(conversion);
                    if (record.Type != "product" && !(record.Type == "operator-request" && permitCheckedChangeInventory)
                        && RefuseCheckedChangeRevision(current, draft, permitCheckedChangeInventory) is Problem frozen)
                        return frozen;
                }
                if (!IsPresenceJudgment(draft)) continue;
                current ??= session.Load();
                foreach (string? signer in record.Signatures.Select(signature => signature.Device).DefaultIfEmpty())
                {
                    if (RecordPresenceRefusal(current, draft, signer) is Problem presenceRequired)
                        return presenceRequired;
                }
            }
            EstateModel proposed = LoadWith(records);
            if (recoveryRemovals.Any(removal => !CheckedChangeUpgrade.IsRecoveryRemovalRevision(proposed, removal)))
                return CheckedChangeConversionProblem("A legacy declaration removal requires the signed inventory recovery that pins it.");
            foreach (RecordEnvelope checkpoint in records.Select(record => record.Envelope)
                .Where(record => record.Type == "history-checkpoint" && HistoryCheckpointType.HasGitRemovals(record.Body)))
            {
                string? refusal = GitDeletionRefusal(proposed, checkpoint.By, checkpoint.Body, checkpoint.Id);
                if (refusal is not null) return new Problem("refused", "Not written: " + refusal, []);
                if (!proposed.Trust.MayAcknowledgeGitDeletion(checkpoint))
                    return new Problem("refused", "Not written: a Git deletion acknowledgment requires a signature from the root operator's admitted presence device.", []);
            }

            if (UnclosedActRefusal(proposed, records, () => LoadWith([])) is Problem unclosed) return unclosed;
            Problem? instructionRefusal = null;
            Problem? basisRefusal = null;
            Validate("checking records and their content", EstateLayout.RecordsDirectory,
                () => CollectInvalid(proposed, records, relevant, permitCheckedChangeForks));
            AuthoredRecord[] parsed = [.. records.Where(record => proposed.ById.GetValueOrDefault(record.Envelope.Id)?.Reference == record.Envelope.Reference)];
            Validate("checking assignment prerequisites", EstateLayout.RecordsDirectory,
                () => AttemptWaits(proposed, parsed, relevant, Validate));
            Validate("checking concurrent paths", EstateLayout.RecordsDirectory,
                () => ConcurrentPathsStart(proposed, parsed, relevant, Validate));

            foreach (AuthoredRecord record in parsed)
            {
                RecordEnvelope envelope = record.Envelope;
                // Recheck under the write lock, including batches whose records were authored elsewhere.
                if (envelope is { Type: "work-order", Supersedes: not null })
                {
                    current ??= session.Load();
                    if (WorkOrderRevisionTimeRefusal(proposed, envelope, recorded: current) is { } backdated)
                    {
                        Keep(backdated);
                        basisRefusal ??= backdated;
                    }
                }
                string? instructionProblem = null;
                Validate("checking instruction closure", record.RelativePath,
                    () => instructionProblem = InstructionClosureProblem(proposed, envelope));
                if (instructionProblem is not null)
                {
                    relevant.Error("operator-request.instructions", record.RelativePath, instructionProblem);
                    if (instructionProblem != InstructionReviewUpgrade.IncompleteMessage)
                        instructionRefusal ??= RefuseInstructionRequest(record, instructionProblem);
                }
                Validate("checking the cut basis", record.RelativePath, () =>
                {
                    if (CutBasisProblem(proposed, envelope, checkInstructions: false) is not { } cut) return;
                    Keep(cut);
                    basisRefusal ??= cut;
                });

                Validate("checking the initial instruction inventory", record.RelativePath, () =>
                {
                    if (envelope.Supersedes is not null || !InstructionReviewUpgrade.IsRequest(envelope)
                        || envelope.Subject is not { } migration || proposed.ById.GetValueOrDefault(migration.Id)?.Reference != migration
                        || !InstructionReviewUpgrade.Content(envelope).Contains(InstructionReviewUpgrade.EmptyText, StringComparer.Ordinal)
                        || InstructionInventoryMatches(proposed, envelope)) return;

                    Problem mismatch = RefuseInstructionRequest(record, $"{InstructionInventoryMismatch(envelope)} Use the exact inventory from the registered clones, then retry the request.");
                    Keep(mismatch);
                    basisRefusal ??= mismatch;
                });

                Validate("checking the repository review baseline", record.RelativePath, () =>
                {
                    if (RepositoryReviewRange.Of(envelope) is { Base: null, Root: string root } baseline
                        && !envelope.Body.GetProperty("range").TryGetProperty("base", out _)
                        && Patterns.GitObjectId.IsMatch(root) && Patterns.GitObjectId.IsMatch(baseline.Head)
                        && envelope.Subject is { } subject && proposed.ById.GetValueOrDefault(subject.Id) is { Type: "resource" } repository
                        && repository.Reference == subject && EstateModel.BodyString(repository, "kind") == "repository"
                        && !RepositoryBaselines.Matches(proposed.Manifest?.Estate, baseline))
                        relevant.Error("review.range-baseline", record.RelativePath,
                            "A baseline names the exact head captured at repository registration or release adoption. Supply a base to review any other range.");
                });
            }

            Problem? writeRefusal = null;
            if (!relevant.HasErrors && basisRefusal is null && interrupted is null)
            {
                IReadOnlyList<RecordWriteJudgment> judgments = Providers.WriteJudgments;
                bool hasPublicationJudgment = judgments.Any(judgment => judgment.Contract == RepositoryPublication.HostWriteContract);
                foreach (AuthoredRecord record in parsed)
                {
                    Validate("checking runtime write judgments", record.RelativePath, () =>
                    {
                        writeRefusal = PublicationWriteCustody(proposed, record.Envelope, hasPublicationJudgment);
                        if (writeRefusal is not null || !runWriteJudgments) return;
                        foreach (RecordWriteJudgment judgment in judgments)
                        {
                            if (judgment.Applies(record.Envelope)
                                && judgment.Judge(this, current ??= session.Load(), proposed, record.Envelope) is Problem denied)
                            {
                                writeRefusal = denied;
                                return;
                            }
                        }
                    });
                    if (writeRefusal is not null || interrupted is not null) break;
                }
            }

            bool errorsBeforePolicy = relevant.HasErrors;
            Problem? policy = JudgePolicySources(parsed, proposed, Validate);
            if (policy is not null) Keep(policy);
            AttachAdvisories(proposed, records, relevant);

            Problem? named = instructionRefusal ?? basisRefusal ?? interrupted ?? writeRefusal ?? (errorsBeforePolicy ? null : policy);
            if (named is not null) return WithValidationFindings(named, relevant);
            return relevant.HasErrors
                ? WithValidationFindings(new Problem("rejected",
                    $"Not written: the estate would be invalid with {(records.Count == 1 ? "this record" : "these records")} ({relevant.Errors} {(relevant.Errors == 1 ? "error" : "errors")}).", []), relevant)
                : null;
        }
        catch (Exception exception) when (IsValidationInterruption(exception))
        {
            return WithValidationFindings(InterruptedValidation(exception, "checking the proposed estate", EstateLayout.RecordsDirectory), relevant);
        }

        void Validate(string stage, string location, Action check)
        {
            try
            {
                check();
            }
            catch (Exception exception) when (IsValidationInterruption(exception))
            {
                Problem refusal = InterruptedValidation(exception, stage, location);
                Keep(refusal);
                interrupted ??= refusal;
            }
        }

        void Keep(Problem refusal)
        {
            foreach (FindingDto finding in refusal.Findings)
                relevant.Add(new Finding(Enum.Parse<Severity>(finding.Severity, ignoreCase: true), finding.Code, finding.Location, finding.Message));
        }
    }

    private static bool IsValidationInterruption(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or CanonicalJsonException
            or JsonException or PolicyInputException;

    private static Problem InterruptedValidation(Exception exception, string stage, string location)
    {
        var path = exception as EstatePathRefusedException;
        string message = path is null
            ? "Not written: the proposed estate could not be validated. Restore readable estate content before retrying."
            : "Not written: " + path.Message;
        return new Problem("refused", message, [new("error", "validation.interrupted", path?.Path ?? location,
            $"Validation stopped while {stage}. {message}")]);
    }

    private static Problem WithValidationFindings(Problem problem, FindingList findings) => findings.Count == 0
        ? problem
        : problem with { Findings = [.. ToFindings(findings, problem.Code).Findings.Concat(problem.Findings).Distinct()] };

    private DocumentChangePlan PrepareDocuments(EstateModel current, IReadOnlyList<AuthoredRecord> records) =>
        !records.Any(r => r.Envelope.Type == "living-document") && !current.Current("living-document").Any(d => GeneratedDocumentContract.IsStrict(current, d))
            ? new(DocumentGenerationStatus.Success, [], [], [])
            : DocumentRecordChanges.Prepare(current, LoadWith(records), [.. records.Select(r => r.Envelope)]);

    /// <summary>The estate as it would be with records added that are not stored yet; as it is without any. Caller holds the gate.</summary>
    private EstateModel LoadWith(IReadOnlyList<AuthoredRecord> records) => records.Count == 0 ? session.Load() : session.LoadWithProposed(records);

    /// <summary>
    /// The errors that keep records out of an estate: every error the estate has with them, the checks' errors about the records
    /// themselves, a new admission or revocation that would count for nothing, a decision dated after its own record, an acceptance by a
    /// principal other than the operator on a review that did not pass, a record whose author is no known principal, a result whose output location carries a URL scheme, a result whose
    /// output no longer has the bytes it claims, a goal recorded impossible without its evaluator's verdict of impossible, and a flow decision that leaves out a record its rules read or whose rules do not hold with the states they name read now. Records not stored yet get the content checks a stored file gets, on their canonical
    /// bytes, since the checks of stored files cannot see them.
    /// </summary>
    /// <summary>
    /// Whether <paramref name="finding"/> is the signature of a device a revocation among <paramref name="records"/> revokes, on a record
    /// dated beyond the authoring tolerance of this runtime's clock. No runtime writes such a record, so it never stops its device's
    /// revocation: the revocation is stored and the record stays reported as <c>signature.revoked</c> for the operator to remove. The
    /// clock, never the revocation's own stated time, decides, so a revocation stated in the past never voids a record honestly signed.
    /// </summary>
    internal static bool InvalidatedByRevocation(EstateModel model, IReadOnlyList<AuthoredRecord> records, Finding finding)
    {
        if (finding.Code != "signature.revoked") return false;
        string path = finding.Location.Split('#')[0];
        if (model.Records.FirstOrDefault(r => r.ExpectedPath == path) is not { } signed
            || signed.AtTime <= DateTimeOffset.UtcNow + global::Vericairn.Records.History.SignedHistory.ClockTolerance) return false;
        foreach (AuthoredRecord authored in records)
        {
            if (model.ById.GetValueOrDefault(authored.Envelope.Id) is not { Type: "admission" } revocation || EstateModel.BodyString(revocation, "status") != "revoked"
                || revocation.Subject is not { } device || model.ById.GetValueOrDefault(device.Id) is not { } revoked) continue;
            // Only the revoked device's own finding: a co-signer's revocation stands on its own.
            string identity = model.Chain(revoked)[0];
            if (finding.Message.StartsWith($"Device {identity} was revoked", StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static FindingList Invalid(EstateModel model, IReadOnlyList<AuthoredRecord> records)
    {
        var relevant = new FindingList();
        CollectInvalid(model, records, relevant);
        if (relevant.HasErrors) AttachAdvisories(model, records, relevant);
        return relevant;
    }

    private static void CollectInvalid(EstateModel model, IReadOnlyList<AuthoredRecord> records, FindingList relevant, bool permitCheckedChangeForks = false)
    {
        RecordEnvelope? conversionPredecessor = records.Count == 1
            ? CheckedChangeUpgrade.ConversionRepairPredecessor(model, records[0].Envelope) : null;
        bool closingRequest = records.Count > 0 && records.All(record => Vericairn.Records.Estate.OperatorRequests.IsClosure(record.Envelope));
        foreach (Finding finding in model.Findings.Where(f => f.Severity == Severity.Error && !InvalidatedByRevocation(model, records, f)))
        {
            if (closingRequest && model.ExcludedClosureFindings.Contains(finding)) continue;
            if ((permitCheckedChangeForks || conversionPredecessor is not null)
                && CheckedChangeUpgrade.IsConversionForkFinding(model, finding, conversionPredecessor)) continue;
            relevant.Add(finding);
        }

        if (closingRequest)
            foreach (Finding duplicate in EstateLoader.UnreadCloseDuplicates(model, records.Select(r => r.Envelope.Subject).OfType<RecordReference>()))
                relevant.Add(duplicate);

        foreach (Finding finding in records.SelectMany(r => EstateChecks.Content(r.RelativePath, r.Bytes)))
        {
            relevant.Add(finding);
        }

        foreach (Finding finding in EstateChecks.Run(model).Where(f => records.Any(r => f.Location.StartsWith(r.RelativePath, StringComparison.Ordinal))))
        {
            relevant.Add(finding);
        }

        // A new record must be checked against the flow that governs it. Retained records keep unavailability as warnings.
        foreach (Finding finding in model.Findings.Where(f => f.Code is FlowDefinition.UnavailableWithLinksCode or StandingAgents.UnavailableRoleCode
            && records.Any(r => f.Location == r.RelativePath)))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // Admission must check defaults against their exact template even if it was available when the draft was authored.
        foreach (Finding finding in model.Findings.Where(f => f.Code == TemplateDefaultsType.UnavailableTemplateCode
            && records.Any(r => r.Envelope.Type == "template-defaults" && f.Location == r.RelativePath)))
        {
            relevant.Add(finding with
            {
                Severity = Severity.Error,
                Message = finding.Message == TemplateDefaultsType.RetainedDefaultsUnavailableMessage
                    ? "The exact template is unavailable, so these defaults cannot be written."
                    : finding.Message,
            });
        }

        foreach (Finding finding in model.Findings.Where(f => f.Code == "result.output-changed" && records.Any(r => f.Location.StartsWith(r.RelativePath, StringComparison.Ordinal))))
        {
            relevant.Add(new Finding(Severity.Error, "result.output-hash", finding.Location, "The file present does not have the hash or size this result claims; name the bytes actually produced."));
        }

        foreach (Finding finding in model.Findings.Where(f => f.Code == DecisionType.RecordTimeCode
            && records.Any(r => f.Location == r.RelativePath + "#body.decidedAt")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.2, a new admission or revocation that would count for nothing, because it would unseat what its own signature or its
        // author's authority rests on, or because its author may not admit as admissions read authority, is refused rather than stored;
        // admissions already in the estate keep these as warnings.
        foreach (Finding finding in model.Findings.Where(f => f.Severity == Severity.Warning && f.Code is "admission.unseats-support" or "admission.author"
            && records.Any(r => f.Location.StartsWith(r.RelativePath, StringComparison.Ordinal))))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.2, a new acceptance by a principal other than the operator rests only on reviews that passed (FIX-85).
        foreach (Finding finding in model.Findings.Where(f => f.Code == AcceptanceType.BasisOutcomeCode
            && records.Any(r => f.Location == r.RelativePath + "#body.basis")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.2, a new result's output locations carry no URL scheme (FIX-97); results already in the estate keep their reading.
        foreach (Finding finding in model.Findings.Where(f => f.Code == ResultType.OutputSchemeCode
            && records.Any(r => f.Location == r.RelativePath + "#body.outputs")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.2, a new repository-resource revision needs the authority its change takes now (OPS-11), however early its time;
        // revisions already in the estate keep their reading.
        foreach (Finding finding in model.Findings.Where(f => f.Severity == Severity.Info && f.Code is ResourceType.LocationAuthorCode or ResourceType.SecurityReportsAuthorCode
            && records.Any(r => f.Location == r.RelativePath)))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.3, a new operation revision keeps its predecessor's intent and target facts (FIX-109); revisions already in the estate
        // keep their reading.
        foreach (Finding finding in model.Findings.Where(f => f.Severity == Severity.Info && f.Code is OperationType.IntentKeptCode or OperationType.TargetKeptCode
            && records.Any(r => f.Location == r.RelativePath + "#body.intent" || f.Location == r.RelativePath + "#body.target")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.4 (PROC-19), a new flow decision names every record its rules read, and its rules hold with the derived states they name
        // read now, when it is written; decisions already in the estate keep their reading, so a later record or a later change of a state
        // never invalidates one or blocks an unrelated write.
        foreach (Finding finding in model.Findings.Where(f => f.Severity == Severity.Info && f.Code is FlowDecisions.ReadCode or FlowDecisions.StateCode
            && records.Any(r => f.Location.StartsWith(r.RelativePath + "#", StringComparison.Ordinal))))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.2, a new record's author is a known principal (FIX-98); records already in the estate keep their reading.
        foreach (Finding finding in model.Findings.Where(f => f.Code == RecordAuthorship.Code && records.Any(r => f.Location == r.RelativePath + "#by")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.3, a new goal-status of impossible stands on the evaluator's verdict of impossible (FIX-116); statuses already in the
        // estate keep their reading.
        foreach (Finding finding in model.Findings.Where(f => f.Code == GoalRules.ImpossibleVerdictCode && records.Any(r => f.Location == r.RelativePath + "#body.status")))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.4 (GOAL-07), a new assignment's occurrence is one its trigger makes as the records stand: an event never the agent's own,
        // and a condition failing over the records it names; assignments already in the estate keep their reading. From GOAL-08, a new
        // disposition of a standing output, or answer to its ask, is by no agent tied to its goal, even by records written after it.
        foreach (Finding finding in model.Findings.Where(f => f.Code is StandingAgents.BoundaryCode or StandingOutputs.BoundaryCode && records.Any(r => f.Location.StartsWith(r.RelativePath, StringComparison.Ordinal))))
        {
            relevant.Add(finding with { Severity = Severity.Error });
        }

        // From 0.9.4 (CODE-73), a new assignment with a path pattern names its repository, and none is narrowed while its run is in flight.
        OverlapBoundary(model, records, relevant);
    }

    // A proposed record's advisory belongs with any refusal unless admission already reported it at a higher severity. Keep advisories
    // from a successful validation too, since a later storage or publication step can still refuse the batch.
    private static void AttachAdvisories(EstateModel model, IReadOnlyList<AuthoredRecord> records, FindingList relevant)
    {
        var reported = relevant.Select(f => (f.Code, f.Location)).ToHashSet();
        foreach (Finding finding in model.Findings.Where(f => f.Severity != Severity.Error
            && records.Any(r => f.Location == r.RelativePath || f.Location.StartsWith(r.RelativePath + "#", StringComparison.Ordinal))
            && !reported.Contains((f.Code, f.Location))))
        {
            relevant.Add(finding);
        }
    }

    /// <summary>Chooses the device that signs a record for its author on this machine, or explains why none can.</summary>
    private string? ResolveSigner(EstateModel model, RecordDraft draft, out IRecordSigner? signer) =>
        ResolveSigner(model, draft, out signer, out _);

    private string? ResolveSigner(EstateModel model, RecordDraft draft, out IRecordSigner? signer, out Problem? presenceRefusal)
    {
        signer = null;
        presenceRefusal = null;
        IReadOnlyList<IDeviceKeyStore> stores = HeldKeyStores();
        RunMcpBinding? bound = null;
        if (runMcpTicket.Value is string ticket)
        {
            bound = RunMcpBinding.Authenticate(model, session.Manifest.Estate, ticket)?.Binding;
            if (bound is null || bound.Principal != draft.By) return "The run MCP binding is invalid, settled or belongs to another principal.";
        }

        bool requiresGitPresence = draft.Type == "history-checkpoint" && HistoryCheckpointType.HasGitRemovals(draft.Body);
        bool revisesInventory = RevisesInstructionInventory(draft);
        List<string> held = [];
        bool unattended = requestDevice.Value is { RequireUnattendedSigner: true };
        bool? requiresVerifiedPresence = null;
        bool preferCutSigner = RenderedCutReview is not null && bound is null && requestDevice.Value is not { Closed: false }
            && mcpRequest.Value is not { Closed: false } && CanCarryCut(model, draft);
        List<RecordEnvelope> devices = model.Current("device").Where(d => EstateModel.BodyString(d, "principal") == draft.By
            && (bound is null ? EstateModel.BodyString(d, "purpose") != "run" : model.Chain(d)[0] == bound.Device))
            .OrderByDescending(d => preferCutSigner && CutDevice(d, remote: false))
            .ThenBy(d => model.Chain(d)[0], StringComparer.Ordinal).ToList();
        // Keys are held under a device's identity, its first record, which signatures name across renames and rotations.
        foreach (string identity in devices.Where(d => !ProfilesOf(d).Contains("token", StringComparer.Ordinal) && SignatureChecks.IsAdmitted(model, d)).Select(d => model.Chain(d)[0]))
        {
            IDeviceKeyStore? store = stores.FirstOrDefault(s => s.Has(identity));
            if (store is not null)
            {
                var candidate = new StoreSigner(store, identity);
                if ((requiresGitPresence || revisesInventory) && !NeedsPresence(candidate, draft, model)) continue;
                requiresVerifiedPresence ??= RequiresVerifiedPresence(model, draft, identity);
                if (requiresVerifiedPresence.Value && (unattended || RequiresPersonAuthor(model, draft) || !IsVerifiedPresenceSigner(model, identity, draft.By)))
                {
                    held.Add(identity);
                    continue;
                }
                signer = candidate;
                return null;
            }
        }

        if (requiresGitPresence) return "A Git deletion acknowledgment requires an admitted key of the root operator that checks presence on this machine.";
        if (requiresVerifiedPresence ?? RequiresVerifiedPresence(model, draft, null))
        {
            presenceRefusal = LocalPresenceRefusal(model, draft, held);
            return presenceRefusal.Message;
        }
        if (bound is not null) return "The bound run device is not available to sign this record.";
        if (revisesInventory) return null;

        RecordEnvelope? estate = model.CurrentEstate;
        string? rootOperator = estate is null ? null : EstateModel.BodyString(estate, "operator");
        // The first authority: the root operator's first device admits itself, once in the estate's history.
        if (draft.Type == "admission" && draft.Subject is not null && draft.By == rootOperator && SignatureChecks.FirstAuthority(model, rootOperator) is null)
        {
            string? own = SignatureChecks.IdentityOf(model, draft.Subject.Id);
            IDeviceKeyStore? store = own is null || !devices.Any(d => model.Chain(d)[0] == own) ? null : stores.FirstOrDefault(s => s.Has(own));
            if (own is not null && store is not null)
            {
                signer = new StoreSigner(store, own);
                return null;
            }
        }

        // From record format 2 an admission is signed whatever the signature policy: unsigned, it would admit or revoke nothing.
        if (draft.Type == "admission" && (model.Manifest?.RecordFormat ?? RecordFormats.First) >= 2)
        {
            return draft.By == rootOperator && SignatureChecks.FirstAuthority(model, rootOperator) is null
                ? "An admission is signed, and the operator has no admitted device yet: create the operator's own device on this machine and admit it from itself first (the estate's first authority); it then signs the admissions of other devices. Nothing was written."
                : $"An admission is signed by an admitted device of its author, and principal {draft.By} has none whose key this machine holds: admit from a machine that holds one, or with the operator's recovery key (--recovery). Nothing was written.";
        }

        bool required = estate is not null && estate.Body.TryGetProperty("policies", out JsonElement policies) && policies.TryGetProperty("signatures", out JsonElement policy) && policy.GetString() == "required";
        if (required && draft.Type == "admission" && draft.By == rootOperator && SignatureChecks.FirstAuthority(model, rootOperator) is not null)
        {
            return "The operator's first device is already admitted, and a device admits itself only once in an estate's history: admit this one from a device already admitted, held on this machine.";
        }

        return required
            ? $"This copy is read-only for principal {draft.By}: no admitted device key is held on this machine. Create a device with 'vericairn devices create' and have an administrator admit it."
            : null;
    }

    private static bool TryParseSubject(string subject, out RecordReference? reference)
    {
        reference = null;
        string[] parts = subject.Split(':', 3);
        if (parts.Length < 2 || !Ulid.IsValid(parts[1]))
        {
            return false;
        }

        string? hash = parts.Length == 3 ? "sha256:" + parts[2].Replace("sha256:", string.Empty, StringComparison.Ordinal) : null;
        if (hash is not null && !ContentHash.IsValid(hash))
        {
            return false;
        }

        reference = new RecordReference(parts[0], parts[1], hash);
        return true;
    }

    /// <summary>
    /// The clock a stated authoring time is held to, the runtime's own clock unless a test gives another: the runtime never authors a
    /// record dated more than five minutes past it.
    /// </summary>
    internal TimeProvider? AuthoringClock { get; set; }

    /// <summary>
    /// Why a stated authoring time is refused, or null: a record is never dated more than five minutes past this runtime's clock, since a
    /// date is its author's statement of when it was written (design/signed-history.md § 8).
    /// </summary>
    private string? FutureTimeRefusal(DateTimeOffset? at)
    {
        DateTimeOffset now = (AuthoringClock ?? WorkerOptions.Clock).GetUtcNow();
        return at is { } stated && stated > now + global::Vericairn.Records.History.SignedHistory.ClockTolerance
            ? $"Not written: the authoring time {RecordParser.FormatTimestamp(stated)} is more than five minutes past this runtime's clock, {RecordParser.FormatTimestamp(now)}. A record states when it was written, never a later time."
            : null;
    }

    private static DateTimeOffset? ParseAt(string? at) =>
        at is not null && RecordParser.IsTimestamp(at)
            ? DateTimeOffset.ParseExact(at, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : null;

    private static WriteOutcome NotFound(string message) => WriteOutcome.Fail(new Problem("not-found", message, []));

    private static FindingsResponse ToFindings(FindingList findings, string summary) =>
        new(summary, findings.Errors, findings.Warnings, findings.Sorted().Select(f => new FindingDto(f.Severity.ToString().ToLowerInvariant(), f.Code, f.Location, f.Message)).ToList());

    private static List<string> ProfilesOf(RecordEnvelope device) =>
        device.Body.TryGetProperty("profiles", out JsonElement profiles) && profiles.ValueKind == JsonValueKind.Array
            ? profiles.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToList()
            : [];

    /// <summary>
    /// Closes the estate. The runs this service supervises are left running, unobserved: a supervision that ends is not a stopped run,
    /// and each stays in flight, charged at its cap, until a worker observes its end.
    /// </summary>
    public void Dispose()
    {
        lock (lifetimeGate)
        {
            closeRequested = true;
            if (clientOperations == 0) CloseResources();
        }
    }

    /// <summary>Authors a record with no signature, for a device to sign or as a candidate the store refuses. Caller holds the gate.</summary>
    private (AuthoredRecord? Record, Problem? Problem) AuthorUnsignedLocked(RecordDraft draft, EstateModel current) => AuthorLocked(draft, current, []);

    /// <summary>A signature a device made elsewhere over the content hash of exactly this record; any other digest is refused.</summary>
    private sealed class PresignedSigner(string deviceId, string hash, string signature) : IRecordSigner
    {
        public string DeviceId => deviceId;

        /// <summary>The content hash the signature is over.</summary>
        public string Hash => hash;

        public RecordSignature Sign(ReadOnlySpan<byte> digest) =>
            digest.SequenceEqual(RecordSigning.Digest(hash))
                ? new RecordSignature(RecordSigning.Algorithm, deviceId, signature)
                : throw new InvalidOperationException("The record differs from the one its device signed.");
    }
}

/// <summary>A device as request authentication sees it now.</summary>
/// <param name="Identity">The device's identity: the id of its first record.</param>
/// <param name="Principal">The principal it acts for.</param>
/// <param name="PublicKey">Its current public key, base64url SubjectPublicKeyInfo.</param>
/// <param name="Profiles">The connectivity profiles it is permitted.</param>
/// <param name="Admission">admitted, revoked or not admitted.</param>
public sealed record DeviceStanding(string Identity, string Principal, string PublicKey, IReadOnlyList<string> Profiles, string Admission);

/// <summary>What a pairing records for its device, decided when the runtime answers the device's hello.</summary>
/// <param name="Record">The device record's id, which becomes the device's identity.</param>
/// <param name="At">The device record's time.</param>
/// <param name="Format">The record format it is written in.</param>
/// <param name="Estate">The estate's id.</param>
/// <param name="EstateName">The estate's name.</param>
/// <param name="Principal">The principal the device acts for.</param>
/// <param name="PrincipalName">Its name.</param>
/// <param name="PrincipalKind">human, agent, service, or unknown.</param>
public sealed record PairingPlan(string Record, string At, long Format, string Estate, string? EstateName, string Principal, string? PrincipalName, string PrincipalKind)
{
    /// <summary>
    /// From 0.9.0 (REMOTE-11): the presence device record's id, at the same time and format, when the device asked for one and the
    /// principal is a person in an estate of record format 2 or later; null otherwise.
    /// </summary>
    public string? PresenceRecord { get; init; }

    // Network pairing sets this from the challenge that tells the client which record to sign.
    internal bool DevelopmentBuildRecords { get; init; } = true;

    /// <summary>The runtime's per-exchange nonce, also used as the challenge for hardware key attestation.</summary>
    public string RuntimeNonce { get; } = PairingProtocol.NewNonce();
}
