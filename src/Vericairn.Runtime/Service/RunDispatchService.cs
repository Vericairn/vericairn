// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

/// <summary>Owns run dispatch receipts, supervision, stop requests and settlement, including its supervision lifetime.</summary>
internal sealed partial class RunDispatchService(
    EstateRecordAccess recordAccess,
    RunAdmissionService runAdmission,
    Func<ProviderRegistry> providers,
    Func<WorkerOptions> workerOptions,
    Func<EstateModel, RecordEnvelope, HeldEffectProjection?> releaseRecovery) : IDisposable
{
    private readonly object gate = recordAccess.Gate;
    private readonly EstateSession session = recordAccess.Session;
    private ProviderRegistry Providers => providers();
    private WorkerOptions WorkerOptions => workerOptions();

    private static readonly JsonSerializerOptions RunRecordJson = new(ProtocolJson.Options) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly ConcurrentDictionary<string, (Task Task, CancellationTokenSource Abandon)> supervisions = new(StringComparer.Ordinal);

    internal RunResponse Start(RunStartRequest request, AuthoredRecord? routed, out RecordWritten? assigned, Func<Problem?>? checkBasis = null, Lazy<MachineDeviceInventory>? custody = null, string? step = null)
    {
        RecoverOrphanedClaudeConfigurations();
        FileStream? claudeConfigurationLease = null;
        try
        {
            RunResponse? refusal = runAdmission.Prepare(request, routed, out RunAdmissionService.AdmittedRun? admitted, out assigned,
                out claudeConfigurationLease, checkBasis: checkBasis, custody: custody);
            if (refusal is null) return Dispatch(admitted!, claudeConfigurationLease);
            RememberExposureRefusal(refusal.Problem, request.Goal, request.Assignment, step);
            return refusal;
        }
        finally
        {
            claudeConfigurationLease?.Dispose();
        }
    }

    private RunResponse Dispatch(RunAdmissionService.AdmittedRun admitted, FileStream? claudeConfigurationLease)
    {
        RunStartRequest request = admitted.Request;
        RunAdmissionService.RunPlan plan = admitted.Plan;
        IAgentLauncher launcher = admitted.Launcher;
        IWorkspaceProvider workspaces = admitted.Workspaces;
        PreparedWorkspace workspace = admitted.Workspace;
        WorkspaceSnapshot baseline = admitted.Baseline;
        RunDirectory directory = admitted.Directory;
        Dictionary<string, string> environment = admitted.Environment;
        RunLimits limits = admitted.Limits;
        string run = admitted.Run;
        string where = admitted.Where;
        RecordWritten intent = admitted.Intent;
        RunResponse Refused(RunResponse response) => admitted.Refused(response);
        // The MCP server configured for the agent's principal, and the run's own files, outside the workspace; then the launch, and the
        // dispatch recorded. A harness that cannot start is a known failure that spent nothing.
        RunSupervisor? supervisor = null;
        HashSet<string> priorAttempts = new(StringComparer.Ordinal);
        IReadOnlyList<(string Device, string Reason)> lapsed = [];
        try
        {
            if (claudeConfigurationLease is not null) RunDirectory.MarkClaudeConfigurationDispatched(claudeConfigurationLease);
            supervisor = runAdmission.Launch(admitted, command =>
                RunSupervisor.Start(run, command, workspace.Path, environment, launcher, directory, WorkerOptions with
                {
                    SetupToken = admitted.Launch.SetupToken,
                    AdapterMeasurement = admitted.Efficiency is null ? null : admitted.Efficiency.Measurement,
                    StopAdapter = admitted.Efficiency is null ? null : admitted.Efficiency.Dispose,
                }, AgentRuns.Amount(Element(plan.Cap), "wallMinutes") ?? 1, AgentRuns.Amount(Element(plan.Cap), "tokens"), limits, TimeSpan.FromSeconds(plan.StallSeconds), liveness => RecordStall(run, request.By, plan.Goal, liveness), Strings(plan.Assignment.Body.GetProperty("brief"), "permittedChanges"), plan.Watch, plan.HistoryRate, signal => RecordSignal(run, request.By, plan.Goal, signal), Element(plan.Selection)), out priorAttempts, out lapsed);
        }
        catch (RunLaunchException exception)
        {
            admitted.Efficiency?.Dispose();
            ReleaseConfigurationAfterBoundary(directory, launcher.Launcher, exception.BoundaryClosed);
            WriteOutcome uncertain = Revise(run, request.By, previous =>
            {
                previous["status"] = "uncertain";
                previous["dispatchedAt"] = RecordParser.FormatTimestamp(exception.LaunchedAt);
            });
            return new RunResponse(run, uncertain.Ok ? "uncertain" : "not-started", "The harness was created but launch observation failed; its full allowance remains reserved pending reconciliation.", false, uncertain.Written ?? intent, Element(plan.Cap), where);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            Problem? launchProblem = (exception as ProviderRefusedException)?.Problem;
            if (directory.RemoveHarnessConfiguration(launcher.Launcher) is string cleanup)
                return Refused(RunProblemAfterCleanup(cleanup, launchProblem));
            // The record says what happened without the reason's words, which can name paths on this machine.
            WriteOutcome failed = Revise(run, request.By, previous =>
            {
                previous["status"] = "known-failure";
                previous["observed"] = new JsonObject { ["summary"] = $"The {launcher.Launcher} harness could not be started on the machine that ran the worker, so nothing ran and nothing is charged.", ["at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow) };
                previous["usage"] = ZeroUsage(plan.Cap);
                previous["executionObserved"] = new RunExecutionObservation(Element(plan.Selection)).Snapshot();
                if (admitted.Efficiency is not null) previous["executionObserved"]!["adapter"] = admitted.Efficiency.Measurement();
            });
            // From 0.9.4 (FIX-159): the message says what was recorded. A launch refused while the estate reports an error, as when a
            // duplicate lands between admission and launch, cannot record its known failure either, so its intent stays not-started.
            string failure = failed.Ok
                ? "The run is recorded as a known failure; nothing ran and nothing is charged."
                : $"Its known failure could not be recorded either ({failed.Problem?.Code ?? "refused"}), so its intent stays not-started: nothing ran, and the run stays in flight, charged at its cap, until a revision settles it.";
            string message = $"The {launcher.Launcher} harness could not be started: {exception.Message} {failure}";
            IReadOnlyList<FindingDto> findings = failed.Problem?.Findings ?? [];
            if (launchProblem is not null) findings = launchProblem.Findings.Union(findings).ToArray();
            return Refused(new RunResponse(run, failed.Ok ? "known-failure" : "not-started", message, false, failed.Written ?? intent, Element(plan.Cap), where,
                new Problem("provider", findings.Count > 0 ? message : exception.Message, findings)));
        }

        if (supervisor is null)
        {
            if (directory.RemoveHarnessConfiguration(launcher.Launcher) is string cleanup)
                return Refused(RunProblemAfterCleanup(cleanup));
            // The record names the exposed device identities. The refusal explains the custody evidence on this machine.
            string[] ids = lapsed.Select(e => e.Device).Where(Ulid.IsValid).Distinct(StringComparer.Ordinal).ToArray();
            string named = string.Join(", ", ids.Take(100));
            string remainder = ids.Length > 100 ? $", and {ids.Length - 100} more" : "";
            string devices = ids.Length == 0 ? "" : $" (devices {named}{remainder})";
            WriteOutcome canceled = Revise(run, request.By, previous =>
            {
                previous["status"] = "canceled";
                previous["observed"] = new JsonObject { ["summary"] = $"Cancelled before dispatch: the final custody check refused launch{devices}. Nothing was launched and nothing is charged.", ["at"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow) };
            });
            string refusal = RunAdmissionService.CustodyRefusal(plan.Goal, lapsed);
            string kept = canceled.Ok
                ? "Its intent is recorded as canceled; nothing was launched and nothing is charged."
                : $"Its cancellation could not be recorded ({canceled.Problem?.Code ?? "refused"}), so its intent stays not-started: nothing was launched, and the run stays in flight, charged at its cap, until a revision settles it.";
            string message = $"Run {run} was cancelled before dispatch: {refusal} {kept}";
            IReadOnlyList<FindingDto> findings = canceled.Problem?.Findings ?? [];
            return Refused(new RunResponse(run, canceled.Ok ? "canceled" : "not-started", message, false, canceled.Written ?? intent, Element(plan.Cap), where,
                new Problem("refused", findings.Count > 0 ? message : refusal, findings)));
        }

        WriteOutcome dispatched;
        try
        {
            WorkerOptions.BeforeDispatchRecord?.Invoke();
            dispatched = RecordDispatch(run, request.By, supervisor.LaunchedAt);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            dispatched = Refuse("The launch was observed but its dispatch could not be persisted; its intent keeps the allowance reserved.");
        }

        var abandon = new CancellationTokenSource();
        // A runtime that supervises a run is long-lived from here on: it judges at every load, as the daemon does (FIX-148). From
        // 0.9.6 (FIX-212) the command's shared reads end here too, so neither the supervision nor the calls that follow it keep
        // copies of a clone for the rest of the run; each reads on its own.
        session.KeepsJudgment = false;
        OperationReads.EndOpen();
        supervisions[run] = (Task.Run(() =>
        {
            try { Supervise(run, request.By, plan.Goal, supervisor, directory, launcher.Launcher, workspaces, workspace, baseline, Strings(plan.Assignment.Body.GetProperty("brief"), "permittedChanges"), priorAttempts, abandon.Token, admitted.Efficiency, Excluded(plan.Assignment)); }
            finally { admitted.Efficiency?.Dispose(); }
        }), abandon);
        string generic = launcher.Generic ? $" The {launcher.Launcher} launcher is labeled: {IAgentLauncher.GenericLabel}." : string.Empty;
        string recorded = dispatched.Ok ? string.Empty : $" Its dispatch could not be recorded ({dispatched.Problem?.Message}); the worker records what it observes when the run ends.";
        return new RunResponse(run, dispatched.Ok ? "dispatched" : "not-started", $"Run {run}: the intent was recorded with its cap before {launcher.Launcher} started as {plan.AgentName} in {where}; the worker observes it until it exits and records its usage. Its result is a claim another principal reviews; nothing is accepted.{generic}{recorded}", true, dispatched.Written ?? intent, Element(plan.Cap), where)
        {
            Notices = plan.Notices,
        };

        RunResponse RunProblemAfterCleanup(string cleanup, Problem? launchProblem = null) =>
            new(run, "not-started", cleanup, false, intent, Element(plan.Cap), where, new Problem("provider", cleanup, launchProblem?.Findings ?? []));
    }

    private static void ReleaseConfigurationAfterBoundary(RunDirectory directory, string launcher, Task? boundaryClosed)
    {
        if (launcher != "claude-code") return;
        if (boundaryClosed is null || boundaryClosed.IsCompleted)
        {
            directory.RemoveHarnessConfiguration(launcher);
            return;
        }

        _ = boundaryClosed.ContinueWith(_ => directory.RemoveHarnessConfiguration(launcher), TaskScheduler.Default);
    }

    /// <summary>Returns the current runs and their budget ledgers.</summary>
    internal RunsResponse Runs()
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            return Runs(model);
        }
    }

    // Caller holds the service gate. The exposure interval uses durable evidence; progress also reads live worker observations.
    internal RunsResponse Runs(EstateModel model, bool includeLocalObservations = true)
    {
        string estate = session.Manifest.Estate;
        IReadOnlyList<AgentRuns.Run> runs = AgentRuns.All(model);
        var rows = new List<RunRow>();
        foreach (AgentRuns.Run run in runs)
        {
            RunDirectory? directory = includeLocalObservations ? WorkerOptions.OpenRunDirectory(estate, run.Id) : null;
            RunObservedState? observed = null;
            var unavailable = new List<string>();
            try { observed = directory?.Read(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                unavailable.Add("The worker's local run observation could not be read; no newer supervision or containment facts are available.");
            }

            RunStop? stop = RecordedStop(run.Latest) ?? (run.InFlight ? observed?.Stop : null);
            if (run.InFlight && directory is not null)
            {
                try
                {
                    if (stop is null)
                        stop = Requested(directory.ReadStop());
                    else if (stop is { EscalatedAt: null, ContainedAt: null } &&
                        directory.ReadContainment() is { SupersedesReason: string predecessor } containment && stop.Reason == predecessor)
                        stop = Requested(containment);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    unavailable.Add("The local stop request could not be read; no newer transmission or containment facts are available.");
                }
            }
            bool hasRecordedSignals = run.Latest.Body.TryGetProperty("signals", out JsonElement recordedSignals);
            IReadOnlyList<RunSignal>? signals = hasRecordedSignals ? RunExposureStatus.RecordedSignals(recordedSignals) : observed?.Signals;
            if (hasRecordedSignals && (recordedSignals.ValueKind != JsonValueKind.Array || recordedSignals.GetArrayLength() != signals!.Count)
                || signals?.Any(signal => signal is null) == true)
            {
                signals = signals?.OfType<RunSignal>().ToArray();
                unavailable.Add("The run observation contains unreadable signals; only the readable signals are shown.");
            }
            if (!run.InFlight && observed is { Settled: not null, Problem: string problem })
            {
                // A post-settlement local transfer failure is visible without rewriting the immutable settlement or adding
                // machine bindings to its records. The provider's refusal is path-free.
                signals = [.. signals ?? [], new RunSignal("audit-unverified", "warning", observed.ExitedAt ?? run.Latest.At, problem)];
            }
            Problem? settlementProblem = run.InFlight ? observed?.SettlementProblem : null;
            if (includeLocalObservations)
            {
                if (settlementProblems.TryGetValue(run.Id, out var unresolved))
                {
                    unavailable.Add(unresolved.Summary);
                    if (unresolved.Problem is { Findings.Count: > 0 } refusal)
                        settlementProblem = settlementProblem is null ? refusal
                            : refusal with { Findings = refusal.Findings.Concat(settlementProblem.Findings).Distinct().ToArray() };
                }
                else if (run.InFlight && observed is { ExitedAt: not null, Settled: null, Problem: not null })
                    unavailable.Add("The run exited but its settlement is unrecorded. Request worker settle to retry from the retained observation.");
            }
            if (unavailable.Count > 0)
            {
                // An unreadable local row must not hide other runs or discard recorded facts. Use
                // the existing signal contract, without inventing a heartbeat or a contained stop.
                List<RunSignal> local = [.. signals ?? []];
                int existing = local.FindIndex(s => s.Code == "audit-unverified" && s.Severity == "warning");
                string summary = string.Join(" ", unavailable);
                if (existing < 0) local.Add(new RunSignal("audit-unverified", "warning", run.Latest.At, summary));
                else local[existing] = local[existing] with { Summary = local[existing].Summary + " " + summary };
                signals = local;
            }
            rows.Add(new RunRow(
                run.Id,
                EstateModel.BodyString(run.Intent, "identity") ?? run.Id,
                run.Launcher,
                run.Principal,
                run.Assignment,
                run.Goal,
                run.Workspace,
                run.Status,
                run.Cap.Clone(),
                run.Usage.ValueKind == JsonValueKind.Object ? run.Usage.Clone() : null,
                Element(Charges(AgentRuns.ChargeOf(run), run.Cap)),
                stop,
                run.InFlight ? observed?.Heartbeat : null,
                run.InFlight && Fresh(observed),
                run.Launcher == "generic" || (includeLocalObservations && Providers.Launcher(run.Launcher)?.Generic == true),
                run.Latest.Body.TryGetProperty("liveness", out JsonElement liveness) ? JsonSerializer.Deserialize<RunLiveness>(liveness, ProtocolJson.Options) : observed?.Liveness,
                run.Latest.Body.TryGetProperty("scope", out JsonElement scope) ? JsonSerializer.Deserialize<RunScope>(scope, ProtocolJson.Options) : null,
                signals,
                run.Intent.Body.TryGetProperty("execution", out JsonElement execution) ? execution.Clone() : null,
                run.Latest.Body.TryGetProperty("executionObserved", out JsonElement executionObserved) ? executionObserved.Clone() : observed?.Execution)
            {
                Machine = RunExposureStatus.Machine(run),
                RetainedSourcePins = includeLocalObservations ? ContextRetrieval.RetainedSources(run.Latest, session.Manifest.Estate) : null,
                OperationHash = includeLocalObservations ? run.Latest.ComputedHash : null,
                OperationRevision = includeLocalObservations ? run.Latest.Id : null,
                SettlementProblem = settlementProblem,
            });
        }

        var ledgers = new List<LedgerRow>();
        foreach (RecordEnvelope goal in model.Current("goal").OrderBy(g => g.At, StringComparer.Ordinal).ThenBy(g => g.Id, StringComparer.Ordinal))
        {
            AgentRuns.Ledger ledger = AgentRuns.Of(model, goal);
            string status = GoalRules.Status(model, goal);
            if (ledger.Runs.Count == 0 && status != "active")
            {
                continue;
            }

            List<LedgerUnit> units = AgentRuns.ChargedUnits.Where(ledger.Budget.ContainsKey)
                .Select(u => new LedgerUnit(u, ledger.Budget[u], ledger.Spent.GetValueOrDefault(u), ledger.Remaining(u)!.Value, u == "currency" ? ledger.Currency : null)).ToList();
            RunFence[] refusals = AgentRuns.StartRefusals(model, goal, null, Element(AgentRuns.CapFor(ledger)))
                .Select(refusal => new RunFence(refusal.Code, refusal.Message)).ToArray();
            ledgers.Add(new LedgerRow(goal.Id, EstateModel.BodyString(goal, "title"), status, units, ledger.InFlight, ledger.Concurrency,
                ledger.AttemptsPerStep, refusals.Select(refusal => refusal.Reason).ToArray()) { Refusals = refusals });
        }

        ExposureOrigins origins = runAdmission.Origins(model);
        return new RunsResponse(rows, ledgers)
        {
            ReadingRunsByMachine = RunExposureStatus.ReadingRuns(origins),
            ExposureStops = RunExposureStatus.Stops(model, origins, releaseRecovery),
            ExposureRefusals = includeLocalObservations ? ExposureRefusals() : [],
        };
    }

    /// <summary>Requests a stop and reports only the containment the worker has observed.</summary>
    internal RunStopResponse RunStop(string run, RunStopRequest request, bool waitForObservation = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(run);
        ArgumentNullException.ThrowIfNull(request);
        if (!Ulid.IsValid(request.By))
        {
            return StopProblem(run, "refused", "The principal asking for the stop is named by a ULID.");
        }

        if (request.GraceSeconds is < 0 or > 3600)
        {
            return StopProblem(run, "refused", "A grace period is from 0 to 3600 seconds.");
        }

        if (request.ExpectedStopReason is not null && (request.ExpectedOperationHash is null || request.GraceSeconds != 0 || string.IsNullOrWhiteSpace(request.Reason)))
        {
            return StopProblem(run, "refused", "A follow-on containment requires the reviewed run operation, the earlier stop and a new zero-grace request.");
        }

        AgentRuns.Run? found;
        string estate;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (model.CurrentPrincipal(request.By) is null)
            {
                return StopProblem(run, "refused", $"Principal {request.By} has no principal record in this estate.");
            }

            found = AgentRuns.Find(model, run);
            estate = session.Manifest.Estate;
            if (found is not null && StopRefusal(model, found, request.By) is string refused)
            {
                return StopProblem(run, "refused", refused);
            }
        }

        if (found is null)
        {
            return StopProblem(run, "not-found", $"No agent run has id or identity {run}.");
        }

        if (!found.InFlight)
        {
            return new RunStopResponse(found.Id, found.Status, $"Run {found.Id} ended as {found.Status}; there is nothing to stop.", false, RecordedStop(found.Latest), new Problem("refused", $"Run {found.Id} ended as {found.Status}; there is nothing to stop.", []));
        }

        RunDirectory directory = WorkerOptions.OpenRunDirectory(estate, found.Id);
        StopRequest asked;
        lock (gate)
        {
            EstateModel model = session.Load();
            if (recordAccess.RequestDeviceRefusal(model) is Problem denied)
            {
                return StopProblem(run, denied.Code, denied.Message);
            }
            if (request.ExpectedOperationHash is not null && ReviewedStopRefusal(model, run, request) is Problem refusal)
            {
                return StopProblem(run, refusal.Code, refusal.Message);
            }

            try
            {
                var stopRequest = new StopRequest(RecordParser.FormatTimestamp(WorkerOptions.Clock.GetUtcNow()), request.By,
                    string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(), request.GraceSeconds)
                {
                    SupersedesReason = request.ExpectedStopReason,
                };
                asked = request.ExpectedStopReason is null ? directory.RequestStop(stopRequest) : directory.RequestContainment(stopRequest);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return StopProblem(found.Id, "unavailable", "The stop request could not be published or read. Any previously published request remains in force; transmission and containment are unconfirmed.");
            }
        }
        if (!waitForObservation)
        {
            return new RunStopResponse(found.Id, "requested", $"The runtime published the stop request for run {found.Id}.", true, Requested(asked));
        }

        RunObservedState? observed = null;
        bool supervised = false;
        bool observationUnavailable = false;
        try
        {
            observed = ReadSteadily(directory);
            supervised = Fresh(observed);
            if (supervised)
            {
                // The supervising worker transmits the stop at its next heartbeat and escalates it after the grace period; this waits for
                // what it observes, never longer than the stop wait, whatever grace the stop names.
                TimeSpan grace = asked.GraceSeconds is int seconds ? TimeSpan.FromSeconds(seconds) : WorkerOptions.Grace;
                TimeSpan wait = grace + (WorkerOptions.Heartbeat * 4) + TimeSpan.FromSeconds(10);
                DateTimeOffset deadline = DateTimeOffset.UtcNow + (wait < WorkerOptions.StopWait ? wait : WorkerOptions.StopWait);
                DateTimeOffset until = deadline;
                // Keep the last observation if the file is absent. An unreadable file ends only this
                // confirmation wait; the published request and independent supervision remain in force.
                while (DateTimeOffset.UtcNow < until)
                {
                    RunObservedState? read = directory.Read();
                    observed = read ?? observed;
                    if (observed?.Stop?.ContainedAt is not null || observed?.ExitedAt is not null || (read is not null && !Fresh(read)))
                    {
                        break;
                    }

                    Thread.Sleep(100);
                }

                // Once the exit is observed, the settlement follows; it records the stop's facts as observed. Within the same deadline.
                DateTimeOffset settling = DateTimeOffset.UtcNow + (WorkerOptions.Heartbeat * 2) + TimeSpan.FromSeconds(10);
                settling = settling < deadline + (WorkerOptions.Heartbeat * 2) ? settling : deadline + (WorkerOptions.Heartbeat * 2);
                while (observed?.ExitedAt is not null && observed.Settled is null && observed.Problem is null && DateTimeOffset.UtcNow < settling)
                {
                    Thread.Sleep(100);
                    observed = directory.Read() ?? observed;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            observationUnavailable = true;
        }

        // No worker observes the run. When the worker that supervised it and its harness are gone and silent past its stall
        // limit, it exited without observation: settle it, its stop recorded as requested, instead of leaving it in flight.
        RunSettleResponse? unobserved = null;
        if (!supervised && !observationUnavailable && observed is { ExitedAt: null, Settled: null })
        {
            lock (gate)
            {
                if (AgentRuns.Find(session.Load(), found.Id) is { InFlight: true } current)
                {
                    unobserved = SettleRetained(current, request.By, recordsChecked: false, unobservedOnly: true);
                }
            }
        }

        RunStop stop = observed?.Stop is { } seen && seen.RequestedAt == asked.RequestedAt && seen.Reason == asked.Reason
            ? seen : new RunStop(asked.RequestedAt, asked.RequestedBy, asked.Reason);
        Problem? settlement = null;
        lock (gate)
        {
            if (AgentRuns.Find(session.Load(), found.Id) is { } latest)
            {
                stop = RecordedStop(latest.Latest) ?? stop;
                if (latest.InFlight) settlement = observed?.SettlementProblem;
            }
        }

        string message = stop.State switch
        {
            "contained" => $"Run {found.Id}: the stop requested by {asked.RequestedBy} at {stop.RequestedAt} was transmitted at {stop.TransmittedAt} ({stop.Transmission}), {(stop.AcknowledgedAt is null ? "not acknowledged by the harness" : $"acknowledged at {stop.AcknowledgedAt} ({stop.Acknowledgment})")}, {(stop.EscalatedAt is null ? "not escalated" : $"escalated at {stop.EscalatedAt} ({stop.Escalation})")}, and observed contained at {stop.ContainedAt}.",
            "requested" => $"Run {found.Id}: the stop is requested at {stop.RequestedAt}, and no worker on this machine transmitted it: {(supervised ? "the worker that observed the run stopped observing it" : "none observes the run")}{(observed?.Heartbeat is string beat ? $", its last heartbeat at {beat}" : string.Empty)}. A stop that is not observed stays requested, and the run stays in flight, charged at its cap.",
            _ => $"Run {found.Id}: the stop requested at {stop.RequestedAt} is {stop.State}{(stop.TransmittedAt is null ? string.Empty : $" (transmitted at {stop.TransmittedAt}: {stop.Transmission})")}; its containment was not observed in time, so it is reported as {stop.State}, never as stopped.",
        };
        if (unobserved is { Ok: true })
        {
            message = $"Run {found.Id}: the stop requested at {stop.RequestedAt} is {stop.State}, and no worker observes the run to transmit or contain it. {unobserved.Message}";
        }
        else if (unobserved?.Problem?.Code is "in-flight" or "unresolved")
        {
            message += " " + unobserved.Message;
        }
        if (unobserved?.Problem is { Findings.Count: > 0 } refusedSettlement)
        {
            settlement = refusedSettlement;
        }
        else if (settlement is not null)
        {
            message += " " + settlement.Message;
        }
        if (observationUnavailable)
        {
            message = $"Run {found.Id}: the stop request is kept; the worker's observation could not be read. The last confirmed stop state is {stop.State}; no additional transmission or containment is inferred.";
        }
        return new RunStopResponse(found.Id, stop.State, message, true, stop, settlement);
    }

    // The caller holds the service gate while checking this pin and publishing the reviewed stop.
    internal Problem? ReviewedStopRefusal(EstateModel model, string run, RunStopRequest request)
    {
        if (AgentRuns.Find(model, run) is not { InFlight: true } current || current.Id != run ||
            current.Latest.ComputedHash != request.ExpectedOperationHash)
            return new("refused", "The reviewed run operation changed. Read it again before requesting a stop.", []);
        if (StopRefusal(model, current, request.By) is string refused) return new("refused", refused, []);
        if (request.ExpectedStopReason is not string predecessor) return null;

        RunDirectory directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run);
        try
        {
            StopRequest? earlier = directory.ReadStop();
            RunObservedState? observed = directory.Read();
            if (earlier is null || earlier.Reason != predecessor || earlier.GraceSeconds == 0 ||
                observed?.ExitedAt is not null || observed?.Stop is { } stop &&
                (stop.Reason != predecessor || stop.EscalatedAt is not null || stop.ContainedAt is not null))
                return new("refused", "The earlier stop has changed or its escalation already began. Inspect the run before acting again.", []);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new("unavailable", "The earlier stop could not be confirmed. Inspect the run before acting again.", []);
        }
    }

    /// <summary>
    /// Who may stop a run, on every profile: an operator; who decides for its goal, its sponsor or, for a goal an agent sponsors, an
    /// operator; and the principal who started it, who recorded its intent. Anyone else is refused before anything is asked of the run.
    /// </summary>
    private static string? StopRefusal(EstateModel model, AgentRuns.Run run, string by, string action = "stop")
    {
        if (model.HasRole(by, Roles.Operator) || string.Equals(run.Intent.By, by, StringComparison.Ordinal))
        {
            return null;
        }

        if (run.Goal is string goal && model.ById.TryGetValue(goal, out RecordEnvelope? revision) && GoalRules.MayEnd(model, model.Latest(revision), by))
        {
            return null;
        }

        return $"Principal {by} may not {action} run {run.Id}: an operator {action}s a run, as do whoever decides for its goal and {run.Intent.By}, who started it.";
    }

    /// <summary>
    /// What the worker observing a run wrote, retrying if its first snapshot appeared just after an absent-file read.
    /// The directory itself retries sharing failures and throws if the snapshot remains unreadable.
    /// </summary>
    private static RunObservedState? ReadSteadily(RunDirectory directory)
    {
        for (int attempt = 0; ; attempt++)
        {
            RunObservedState? state = directory.Read();
            if (state is not null || attempt >= 20 || !File.Exists(directory.StateFile))
            {
                return state;
            }

            Thread.Sleep(50);
        }
    }

    /// <summary>A stop asked of a run that no worker has transmitted: reported as requested, never as stopped.</summary>
    private static RunStop? Requested(StopRequest? asked) => asked is null ? null : new RunStop(asked.RequestedAt, asked.RequestedBy, asked.Reason);

    /// <summary>The facts of the stop a revision of a run records, or null.</summary>
    private static RunStop? RecordedStop(RecordEnvelope revision)
    {
        if (!revision.Body.TryGetProperty("stop", out JsonElement stop) || stop.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? Text(string name) => stop.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new RunStop(Text("requestedAt") ?? "?", Text("requestedBy") ?? "?", Text("reason"), Text("transmittedAt"), Text("transmission"), Text("acknowledgedAt"), Text("acknowledgment"), Text("escalatedAt"), Text("escalation"), Text("containedAt"));
    }

    /// <summary>True when a worker on this machine observes the run now: its state shows it running, with a recent heartbeat.</summary>
    private bool Fresh(RunObservedState? observed) =>
        observed is { ExitedAt: null, Settled: null, Heartbeat: string beat }
        && DateTimeOffset.TryParseExact(beat, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset last)
        && WorkerOptions.Clock.GetUtcNow() - last <= TimeSpan.FromSeconds(Math.Max(3 * observed.HeartbeatSeconds, 2) + 2);

    /// <summary>Records one attention ask for a worker-observed stall, without claiming the agent is blocked or notifying anyone.</summary>
    private string? RecordStall(string run, string by, string goalId, RunLiveness liveness)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            RecordEnvelope? existing = model.Records.FirstOrDefault(a => a.Type == "ask" && a.Subject?.Type == "operation" && a.Subject.Id == run
                && EstateModel.BodyString(a, "question")?.Contains("no stdout event for", StringComparison.Ordinal) == true);
            if (existing is not null)
            {
                return existing.Id;
            }

            AgentRuns.Run? found = AgentRuns.Find(model, run);
            RecordEnvelope? goal = AgentRuns.GoalAt(model, goalId);
            if (found is null || goal is null)
            {
                return null;
            }

            string to = GoalRules.AccepterOf(model, goal).Principal ?? by;
            var body = new JsonObject
            {
                ["to"] = to,
                ["goal"] = goal.Id,
                ["state"] = "open",
                ["question"] = $"Run {run} needs attention: at {liveness.AttentionAt} the worker observed no stdout event for {liveness.StallSeconds.ToString(CultureInfo.InvariantCulture)} seconds. Inspect the run?",
                ["recommendation"] = "Inspect the run's locally retained output and its assignment before deciding whether another attempt is needed.",
                ["consequence"] = "If the event stream stays silent for twice the stall limit, the worker stops and contains the run. Its allowance stays reserved until observed settlement; silence is the worker's observation, never the agent's claim.",
            };
            WriteOutcome written = recordAccess.WriteLocked(new RecordDraft("ask", by, Element(body), found.Intent.Reference), model);
            return written.Ok ? written.Written!.Id : null;
        }
    }

    private string? RecordSignal(string run, string by, string goalId, RunSignal signal)
    {
        try
        {
            WorkerOptions.BeforeAttentionRecord?.Invoke();
            lock (gate)
            {
                EstateModel model = session.Load();
                string prefix = $"Run {run} [{signal.Code}/{signal.Severity}]";
                RecordEnvelope? existing = model.Records.FirstOrDefault(a => a.Type == "ask" && a.Subject?.Type == "operation" && a.Subject.Id == run
                    && EstateModel.BodyString(a, "question")?.StartsWith(prefix, StringComparison.Ordinal) == true);
                if (existing is not null)
                {
                    return existing.Id;
                }

                AgentRuns.Run? found = AgentRuns.Find(model, run);
                RecordEnvelope? goal = AgentRuns.GoalAt(model, goalId);
                if (found is null || goal is null)
                {
                    return null;
                }

                JsonObject body = SignalAskBody(model, goal, run, by, signal, settled: false);
                WriteOutcome written = recordAccess.WriteLocked(new RecordDraft("ask", by, Element(body), found.Intent.Reference), model);
                return written.Ok ? written.Written!.Id : null;
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static JsonObject SignalAskBody(EstateModel model, RecordEnvelope goal, string run, string by, RunSignal signal, bool settled) => new()
    {
        ["to"] = GoalRules.AccepterOf(model, goal).Principal ?? by,
        ["goal"] = goal.Id,
        ["state"] = "open",
        ["question"] = $"Run {run} [{signal.Code}/{signal.Severity}] needs attention at {signal.At}: {signal.Summary} Inspect the run?",
        ["recommendation"] = "Inspect the worker's observation, the locally retained output and the assignment before deciding on another attempt.",
        ["consequence"] = settled
            ? "The run has exited. Its observation remains for review; another run needs fresh admission."
            : signal.Severity == "critical"
            ? "The worker asks the existing stop path to contain this run. Its allowance remains reserved until the whole boundary is observed exited."
            : "This warning does not stop the run. The observation remains for review; continued looping or abnormal spending may reach a critical threshold.",
    };

    /// <summary>Observes a run until its exit, then records its settlement, and marks its goal budget-limited when it crossed a cap.</summary>
    // From 0.9.4 (CODE-73), the brief's exclusions, which the settlement's scope audit counts as outside.
    private static List<string> Excluded(RecordEnvelope assignment) =>
        assignment.Body.TryGetProperty("brief", out JsonElement brief) && brief.ValueKind == JsonValueKind.Object && brief.TryGetProperty("excludedChanges", out _) ? Strings(brief, "excludedChanges") : [];

    private void Supervise(string run, string by, string goalId, RunSupervisor supervisor, RunDirectory directory, string launcher, IWorkspaceProvider workspaces, PreparedWorkspace workspace, WorkspaceSnapshot baseline, IReadOnlyList<string> permitted, HashSet<string> priorAttempts, CancellationToken abandon, EfficiencyRun? efficiency = null, IReadOnlyList<string>? excluded = null)
    {
        RunOutcome? outcome;
        try
        {
            outcome = supervisor.Supervise(abandon);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            ReleaseConfigurationAfterBoundary(directory, launcher, supervisor.WhenNativeResourcesClosed);
            supervisor.Settled(null, $"The worker lost its observation of the run: {exception.Message}");
            return;
        }
        finally { efficiency?.Dispose(); }

        if (outcome is null)
        {
            ReleaseConfigurationAfterBoundary(directory, launcher, supervisor.WhenNativeResourcesClosed);
            return;
        }

        RunScope scope;
        IReadOnlyList<RunSignal> workspaceSignals = [];
        WorkspaceCommits? commits = null;
        string? observedCommit = null;
        try
        {
            scope = excluded is { Count: > 0 } ? workspaces.CheckScope(workspace, baseline, permitted, excluded) : workspaces.CheckScope(workspace, baseline, permitted);
            workspaceSignals = workspaces.SettlementSignals(workspace, outcome.ExitedAt);
            if (scope.Problem is null && scope.OutsideCount == 0 && scope.Changed > 0 && outcome is { ExitCode: 0, Stop: null })
            {
                bool eligible;
                lock (gate)
                {
                    EstateModel model = session.Load();
                    eligible = AgentRuns.Find(model, run) is { InFlight: true } active && WorkerCommitObservation.Eligible(model, active.Intent);
                }
                if (eligible)
                    observedCommit = workspaces.CommitCleanChanges(workspace, baseline, permitted, excluded ?? []);
            }
            if (scope.Problem is null) commits = workspaces.SettlementCommits(workspace);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException or RegexMatchTimeoutException)
        {
            scope = new RunScope(0, 0, [], "The workspace scope audit could not complete; scope is unverified.");
        }

        if (scope.OutsideCount > 0 || scope.Problem is not null)
        {
            var signal = new RunSignal("scope-settlement", "warning", RecordParser.FormatTimestamp(outcome.ExitedAt),
                $"The worker's final scope audit found {scope.OutsideCount.ToString(CultureInfo.InvariantCulture)} paths outside the brief{(scope.Problem is null ? "." : "; the audit is incomplete.")} The run's boundary has already exited; review its changes.");
            outcome = outcome with { Signals = [.. outcome.Signals ?? [], signal] };
        }
        if (workspaceSignals.Count > 0)
            outcome = outcome with { Signals = [.. outcome.Signals ?? [], .. workspaceSignals] };
        supervisor.RetainSettlement(outcome, scope, commits);
        if (directory.RemoveHarnessConfiguration(launcher) is string cleanup)
        {
            supervisor.Settled(null, cleanup);
            return;
        }
        string? seen = null;

        try
        {
            lock (gate)
            {
                EstateModel model = session.Load();
                AgentRuns.Run? found = AgentRuns.Find(model, run);
                bool During(RecordEnvelope record) => string.CompareOrdinal(record.At, RecordParser.FormatTimestamp(outcome.LaunchedAt)) >= 0
                    && string.CompareOrdinal(record.At, RecordParser.FormatTimestamp(outcome.ExitedAt)) <= 0;
                List<RecordEnvelope> attempts = found is null ? [] : [.. model.OfType("attempt").Where(a => a.Subject?.Id == found.Assignment && a.By == found.Principal && !priorAttempts.Contains(a.Id) && During(a))];

                // From 0.9.4 (FIX-155), the settlement names the completed or partial result the agent recorded during the run, on an attempt
                // of this run, as seen at its exit: the one sign of a standing agent's success its failure pause reads, so that no result
                // written after the settlement, whatever date it claims, makes the run a success.
                seen = attempts.SelectMany(a => model.About(a.Id, "result")).Where(r => r.By == found!.Principal && During(r) && EstateModel.BodyString(r, "outcome") is "completed" or "partial")
                    .OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault()?.Id;
                if (found is not null && attempts.Count == 0)
                {
                    var signal = new RunSignal("attempt-missing", "warning", RecordParser.FormatTimestamp(outcome.ExitedAt),
                        "The run settled without the agent's attempt on its assignment during the run. A clean harness exit does not establish that the agent did the work.");
                    outcome = outcome with { Signals = [.. outcome.Signals ?? [], signal] };
                }
                supervisor.RetainSettlement(outcome, scope, commits, prepared: true);
                if (found is { Status: "not-started" })
                {
                    WriteOutcome recovered = RecordDispatch(run, by, outcome.LaunchedAt);
                    if (!recovered.Ok)
                    {
                        supervisor.Settled(null, "The observed dispatch could not be recorded; the allowance remains reserved.");
                        return;
                    }
                }
            }

            lock (gate)
            {
                string? status = null;
                WriteOutcome settled = Revise(run, by, previous => status = Settle(previous, outcome, scope, result: seen, commits: commits)["status"]?.GetValue<string>(),
                    observedExit: true);
                if (!settled.Ok)
                {
                    supervisor.Settled(null, settled.Problem?.Message, settled.Problem);
                    return;
                }

                if (observedCommit is not null && commits?.Head == observedCommit && settled.Written is { } observation)
                    WorkerCommitObservation.Remember(session.Manifest.Estate, run, observation, observedCommit);

                string? transferProblem;
                try
                {
                    transferProblem = workspaces.RetainForReview(workspace);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
                {
                    transferProblem = "The run settled, but its workspace branch could not be retained in the registered clone. Preserve the workspace for review.";
                }
                settlementProblems.Remove(run);
                supervisor.Settled(status, transferProblem);
                EstateModel model = session.Load();
                if (AgentRuns.GoalAt(model, goalId) is RecordEnvelope goal && RunAdmissionService.Crossed(AgentRuns.Of(model, goal)) is { Count: > 0 } crossed)
                {
                    AgentRuns.Ledger ledger = AgentRuns.Of(model, goal);
                    runAdmission.MarkBudgetLimited(model, goal, by, string.Join("; ", crossed.Select(ledger.Describe)) + ".");
                }
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or IOException or InvalidOperationException)
        {
            supervisor.Settled(null, exception.Message);
        }
    }

    private WriteOutcome RecordDispatch(string run, string by, DateTimeOffset launchedAt) => Revise(run, by, previous =>
    {
        previous["status"] = "dispatched";
        previous["dispatchedAt"] = RecordParser.FormatTimestamp(launchedAt);
    });

    /// <summary>
    /// The settlement of a run: its observed effect, its usage unit by unit, the units not reported, and a stop's facts; for an observed
    /// success, the result its agent recorded during the run, when the worker saw one at its exit, in observed.reference.
    /// </summary>
    private JsonObject Settle(JsonObject body, RunOutcome outcome, RunScope scope, TimeSpan? minute = null, double? heartbeatSeconds = null, string? result = null, WorkspaceCommits? commits = null)
    {
        JsonElement cap = body["cap"] is JsonNode node ? Element(node.AsObject()) : default;
        TimeSpan elapsed = outcome.Elapsed ?? (outcome.ExitedAt - outcome.LaunchedAt);
        JsonObject usage = Usage(cap, elapsed, minute ?? WorkerOptions.Minute, outcome.Tokens, outcome.Price, outcome.PriceUnit);
        string took = elapsed.TotalSeconds < 120 ? $"{Math.Round(elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds" : $"{Math.Round(elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture)} minutes";
        string summary;
        if (outcome.Stop is RunStop stop)
        {
            body["status"] = "known-failure";
            body["stop"] = Stop(stop);
            summary = $"Stopped at the request of {(stop.RequestedBy == "worker" ? "the worker" : stop.RequestedBy)}{(stop.Reason is null ? string.Empty : ": " + stop.Reason)}. The stop was transmitted at {stop.TransmittedAt ?? "no time"}, {(stop.AcknowledgedAt is null ? "not acknowledged" : "acknowledged at " + stop.AcknowledgedAt)}, {(stop.EscalatedAt is null ? "not escalated" : "escalated at " + stop.EscalatedAt)}, and observed contained at {stop.ContainedAt}; the harness exited with code {outcome.ExitCode.ToString(CultureInfo.InvariantCulture)} after {took}.";
        }
        else
        {
            body["status"] = outcome.ExitCode == 0 ? "observed-success" : "known-failure";
            summary = outcome.ExitCode == 0
                ? $"The harness exited with code 0 after {took}. That it ran to its end is all this records: its claim of done is its result, which another principal reviews."
                : $"The harness exited with code {outcome.ExitCode.ToString(CultureInfo.InvariantCulture)} after {took}.";
        }

        if (scope.OutsideCount > 0 || scope.Problem is not null)
        {
            summary += $" Scope attention: {scope.OutsideCount.ToString(CultureInfo.InvariantCulture)} changed paths outside the assignment's permitted paths. " + scope.Problem;
        }

        if (body["execution"] is JsonObject execution)
        {
            body["executionObserved"] = outcome.Execution is JsonElement facts ? JsonNode.Parse(facts.GetRawText()) : new RunExecutionObservation(Element(execution)).Snapshot();
        }
        body["scope"] = JsonSerializer.SerializeToNode(scope, RunRecordJson);
        if (session.Manifest.RecordFormat >= 3 && commits is not null)
        {
            body["commits"] = new JsonObject { ["base"] = commits.Base, ["head"] = commits.Head };
        }
        body["signals"] = JsonSerializer.SerializeToNode(outcome.Signals ?? [], RunRecordJson);
        body["observed"] = new JsonObject { ["summary"] = summary, ["at"] = RecordParser.FormatTimestamp(outcome.ExitedAt) };
        if (result is not null && body["status"]?.GetValue<string>() == "observed-success")
        {
            body["observed"]!["reference"] = result;
        }

        body["dispatchedAt"] ??= RecordParser.FormatTimestamp(outcome.LaunchedAt);
        body["usage"] = usage;
        if (outcome.Liveness is not null)
        {
            body["liveness"] = JsonSerializer.SerializeToNode(outcome.Liveness, RunRecordJson);
        }

        JsonArray evidence = body["evidence"] as JsonArray ?? [];
        foreach (RunSignal signal in outcome.Signals?.Where(s => s.Code == "attempt-missing") ?? [])
        {
            evidence.Add(new JsonObject { ["summary"] = signal.Summary });
        }
        evidence.Add(new JsonObject { ["summary"] = $"Observed by the worker on the machine that ran it at {outcome.Heartbeats.ToString(CultureInfo.InvariantCulture)} heartbeats every {(heartbeatSeconds ?? WorkerOptions.Heartbeat.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds, from {RecordParser.FormatTimestamp(outcome.LaunchedAt)} to its exit at {RecordParser.FormatTimestamp(outcome.ExitedAt)}; its output is kept on that machine." });
        if (outcome.EscalationFailure is string failure)
        {
            evidence.Add(new JsonObject { ["summary"] = failure });
        }

        body["evidence"] = evidence;
        return body;
    }

    private void ObserveWritten(AgentRuns.Run run, JsonObject body)
    {
        if (session.Manifest.RecordFormat < 3
            || body["status"]?.GetValue<string>() is not ("observed-success" or "known-failure" or "canceled")
            || !run.InFlight) return;
        RunDirectory directory = WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id);
        try
        {
            ObservedMcpWrites.Observation observed = ObservedMcpWrites.Read(directory);
            if (observed.Count > 0 || !observed.Complete)
                body["writtenObserved"] = JsonSerializer.SerializeToNode(observed, ProtocolJson.Options);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            body["writtenObserved"] = JsonSerializer.SerializeToNode(new ObservedMcpWrites.Observation(0, [], false), ProtocolJson.Options);
        }

        if (ObservedMcpWrites.HasRead(directory))
        {
            JsonArray signals = body["signals"] as JsonArray ?? [];
            signals.Add(new JsonObject { ["code"] = "outside-read", ["severity"] = "warning",
                ["at"] = body["observed"]?["at"]?.DeepClone(), ["summary"] = "The run's bound MCP server served outside text by pin." });
            body["signals"] = signals;
        }
        if (ObservedMcpWrites.HasHeld(directory))
        {
            JsonArray signals = body["signals"] as JsonArray ?? [];
            signals.Add(new JsonObject { ["code"] = "private-read", ["severity"] = "warning",
                ["at"] = body["observed"]?["at"]?.DeepClone(), ["summary"] = "The run's bound MCP server served a private record." });
            body["signals"] = signals;
        }
    }

    /// <summary>
    /// A run's usage unit by unit: wall minutes from its elapsed time, and tokens and currency as reported; a unit its cap states
    /// that was not reported is listed as unreported, which the ledger charges at the cap. A run that exited without observation
    /// is charged at most its cap in each unit it reported.
    /// </summary>
    private static JsonObject Usage(JsonElement cap, TimeSpan elapsed, TimeSpan minute, long? tokens, long? price, string? priceUnit, bool atMostCap = false)
    {
        long minutes = (long)Math.Ceiling(Math.Max(elapsed.Ticks, 0) / (double)minute.Ticks);
        var usage = new JsonObject { ["wallMinutes"] = Capped(minutes, "wallMinutes") };
        var unreported = new JsonArray();
        if (tokens is long reported)
        {
            usage["tokens"] = Capped(reported, "tokens");
        }
        else if (AgentRuns.Amount(cap, "tokens") is not null)
        {
            unreported.Add("tokens");
        }

        if (price is long amount && priceUnit is string unit && (AgentRuns.CurrencyUnit(cap) ?? unit) == unit)
        {
            usage["currency"] = new JsonObject { ["amount"] = Capped(amount, "currency"), ["unit"] = unit };
        }
        else if (AgentRuns.Amount(cap, "currency") is not null)
        {
            unreported.Add("currency");
        }

        usage["unreported"] = unreported;
        return usage;

        long Capped(long value, string name) => atMostCap && AgentRuns.Amount(cap, name) is long most && value > most ? most : value;
    }

    private static JsonObject Stop(RunStop stop)
    {
        var json = new JsonObject { ["requestedAt"] = stop.RequestedAt, ["requestedBy"] = stop.RequestedBy };
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                json[name] = value.Length > 2000 ? value[..1999] + "…" : value;
            }
        }

        Add("reason", stop.Reason);
        Add("transmittedAt", stop.TransmittedAt);
        Add("transmission", stop.Transmission);
        Add("acknowledgedAt", stop.AcknowledgedAt);
        Add("acknowledgment", stop.Acknowledgment);
        Add("escalatedAt", stop.EscalatedAt);
        Add("escalation", stop.Escalation);
        Add("containedAt", stop.ContainedAt);
        return json;
    }

    /// <summary>Writes the next revision of a run's operation from its latest, as the change makes it.</summary>
    private WriteOutcome Revise(string run, string by, Action<JsonObject> change, bool observedExit = false)
    {
        lock (gate)
        {
            EstateModel model = session.Load();
            AgentRuns.Run? found = AgentRuns.Find(model, run);
            if (found is null)
            {
                return Refuse($"No agent run has id {run}.");
            }

            JsonObject body = JsonNode.Parse(found.Latest.Body.GetRawText())!.AsObject();
            change(body);
            ObserveWritten(found, body);
            ObserveSearches(found, body);
            ObserveSources(found, body);
            var draft = new RecordDraft("operation", by, Element(body), found.Latest.Subject, found.Latest.Id);
            if (body["status"]?.GetValue<string>() is not ("observed-success" or "known-failure" or "canceled"))
            {
                return recordAccess.WriteLocked(draft, model);
            }

            if (!observedExit) return SettleAttentionLocked(model, found, draft);

            string settlement = Ulid.NewUlid().Value;
            var prior = recordAccess.SupervisedExit;
            recordAccess.SupervisedExit = (settlement, found.Intent.Reference);
            try { return SettleAttentionLocked(model, found, draft with { Id = settlement }); }
            finally { recordAccess.SupervisedExit = prior; }
        }
    }

    // The searches the run's MCP server served its agent are recorded once, with whichever revision settles the run, from record
    // format 3. A log that cannot be read never holds the settlement: the run settles, and its list says it is incomplete.
    private void ObserveSearches(AgentRuns.Run run, JsonObject body)
    {
        if (session.Manifest.RecordFormat < 3 || body["searchesObserved"] is not null || body["status"]?.GetValue<string>() is not ("observed-success" or "known-failure")
            || EstateModel.BodyString(run.Latest, "status") is "observed-success" or "known-failure" or "canceled") return;
        try
        {
            if (Search.ObservedSearches.Read(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id)) is JsonObject searches) body["searchesObserved"] = searches;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException
            or Records.Canonical.CanonicalJsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            body["searchesObserved"] = Search.ObservedSearches.Incomplete();
        }
    }

    // A retrieval run's sources (RUN-04) are recorded once, with whichever revision settles the run, from its log in the run's custody. A
    // log this machine cannot read, or a run directory it does not hold, never holds the settlement: the list says it is incomplete.
    private void ObserveSources(AgentRuns.Run run, JsonObject body)
    {
        if (session.Manifest.RecordFormat < 3 || body["sourcesObserved"] is not null || body["status"]?.GetValue<string>() is not ("observed-success" or "known-failure")
            || EstateModel.BodyString(run.Latest, "status") is "observed-success" or "known-failure" or "canceled" || body["execution"]?["retrieval"] is null) return;
        try
        {
            body["sourcesObserved"] = RunSources.Read(WorkerOptions.OpenRunDirectory(session.Manifest.Estate, run.Id)) ?? RunSources.Incomplete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException
            or Records.Canonical.CanonicalJsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            body["sourcesObserved"] = RunSources.Incomplete();
        }
    }

    // Process attention ends with the run; settlement review starts there. Reserve new ask ids before hashing the operation,
    // then pin those asks to that hash. The operation, new asks and old ask withdrawals are judged and journaled together.
    // A person may already have answered a process ask; only this run's still-waiting process warnings are withdrawn.
    private WriteOutcome SettleAttentionLocked(EstateModel model, AgentRuns.Run run, RecordDraft draft)
    {
        List<RecordEnvelope> waiting = ProcessAttention(model, run);
        List<RecordDraft> reviews = SettlementReviewAsks(model, run, ref draft);
        if (waiting.Count == 0 && reviews.Count == 0)
        {
            return recordAccess.WriteLocked(draft, model);
        }

        (AuthoredRecord? settlement, Problem? refusal) = recordAccess.AuthorLocked(draft, model);
        if (settlement is null) return WriteOutcome.Fail(refusal!);
        var records = new List<AuthoredRecord> { settlement };
        foreach (RecordDraft review in reviews)
        {
            (AuthoredRecord? asked, Problem? askRefusal) = recordAccess.AuthorLocked(review with { Subject = settlement.Envelope.Reference }, model);
            if (asked is null) return WriteOutcome.Fail(askRefusal!);
            records.Add(asked);
        }
        foreach (RecordEnvelope ask in waiting)
        {
            (AuthoredRecord? withdrawn, Problem? withdrawalRefusal) = recordAccess.AuthorLocked(AttentionWithdrawal(run, settlement.Envelope, ask), model);
            if (withdrawn is null) return WriteOutcome.Fail(withdrawalRefusal!);
            records.Add(withdrawn);
        }

        (IReadOnlyList<RecordWritten> written, Problem? rejected) = recordAccess.StoreTogetherLocked(records, "Settle a run, open its settlement review asks and withdraw its process attention asks.", null);
        return rejected is null ? WriteOutcome.Success(written[0]) : WriteOutcome.Fail(rejected);
    }

    private List<RecordDraft> SettlementReviewAsks(EstateModel model, AgentRuns.Run run, ref RecordDraft draft)
    {
        var reviews = new List<RecordDraft>();
        JsonObject operation = JsonNode.Parse(draft.Body.GetRawText())!.AsObject();
        if (operation["signals"] is not JsonArray signals || run.Goal is not string goalId
            || AgentRuns.GoalAt(model, goalId) is not RecordEnvelope goal) return reviews;
        foreach (JsonObject node in signals.OfType<JsonObject>())
        {
            if (node["code"]?.GetValue<string>() is not ("attempt-missing" or "scope-settlement") || node["attention"] is not null) continue;
            try
            {
                WorkerOptions.BeforeAttentionRecord?.Invoke();
                RunSignal signal = node.Deserialize<RunSignal>(RunRecordJson)!;
                string id = Ulid.NewUlid().Value;
                reviews.Add(new RecordDraft("ask", draft.By, Element(SignalAskBody(model, goal, run.Id, draft.By, signal, settled: true)), Id: id));
                node["attention"] = id;
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Keep the observation without an attention id, as with failed attention recording during supervision.
            }
        }
        draft = draft with { Body = Element(operation) };
        return reviews;
    }

    /// <summary>The usage of a run that never started: nothing in each unit its cap states.</summary>
    private static JsonObject ZeroUsage(JsonObject cap)
    {
        var usage = new JsonObject { ["wallMinutes"] = 0 };
        if (cap.ContainsKey("tokens"))
        {
            usage["tokens"] = 0;
        }

        if (cap["currency"] is JsonObject currency)
        {
            usage["currency"] = new JsonObject { ["amount"] = 0, ["unit"] = currency["unit"]?.GetValue<string>() };
        }

        usage["unreported"] = new JsonArray();
        return usage;
    }

    /// <summary>A run's charge by unit, as JSON in the units of its cap.</summary>
    private static JsonObject Charges(IReadOnlyDictionary<string, long> charge, JsonElement cap)
    {
        var json = new JsonObject();
        foreach ((string unit, long value) in charge.OrderBy(c => AgentRuns.ChargedUnits.IndexOf(c.Key)))
        {
            json[unit] = unit == "currency" ? new JsonObject { ["amount"] = value, ["unit"] = AgentRuns.CurrencyUnit(cap) } : value;
        }

        return json;
    }

    /// <summary>Leaves every run this service supervises running and unobserved, and waits until each supervision has let go.</summary>
    public void Dispose()
    {
        var tasks = new List<Task>();
        foreach ((string _, (Task task, CancellationTokenSource abandon)) in supervisions)
        {
            abandon.Cancel();
            tasks.Add(task);
        }

        try
        {
            Task.WaitAll([.. tasks], WorkerOptions.Heartbeat * 2 + TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // A supervision that failed has let go too.
        }

        foreach ((string _, (Task _, CancellationTokenSource abandon)) in supervisions)
        {
            abandon.Dispose();
        }

        supervisions.Clear();
    }

    private static RunStopResponse StopProblem(string run, string code, string message) =>
        new(run, "none", message, false, Problem: new Problem(code, message, []));

}
