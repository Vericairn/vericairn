// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>What a supervised run ended with, as the worker observed it.</summary>
/// <param name="ExitCode">The harness's exit code.</param>
/// <param name="LaunchedAt">When it started.</param>
/// <param name="ExitedAt">When its exit was observed.</param>
/// <param name="Heartbeats">How many times the worker observed it running.</param>
/// <param name="Tokens">The tokens it reported, when it reported any.</param>
/// <param name="Price">The price it reported, in minor units, when its launcher reads one.</param>
/// <param name="PriceUnit">The price's currency.</param>
/// <param name="Liveness">Worker-observed silence and stall handling.</param>
/// <param name="EscalationFailure">An escalation failure retained after retry.</param>
/// <param name="Elapsed">Monotonic time observed from launch through containment, when available.</param>
/// <param name="Signals">The worker's event-stream observations.</param>
/// <param name="Stop">A stop's facts, when one was asked.</param>
/// <param name="Execution">Reported execution facts, discrepancies and unknowns.</param>
public sealed record RunOutcome(int ExitCode, DateTimeOffset LaunchedAt, DateTimeOffset ExitedAt, long Heartbeats, long? Tokens, long? Price, string? PriceUnit, RunStop? Stop, string? EscalationFailure = null, RunLiveness? Liveness = null, TimeSpan? Elapsed = null, IReadOnlyList<RunSignal>? Signals = null, JsonElement? Execution = null);

/// <summary>
/// The worker's supervision of one harness process (the estate's design/goals.md § 7, steps 4 and 6). It observes the process at
/// every heartbeat, reads its output through its launcher for usage and for an acknowledged stop, and settles nothing itself: only
/// the whole boundary's observed exit ends supervision, so output that closes or a connection lost is not a stopped run. A stop asked of
/// the run is transmitted once (the stop file the harness is told of, and SIGTERM on Linux and macOS); if the harness has not
/// stopped within the grace period, escalation terminates its launch boundary and is retried after failure. Containment requires
/// observing the whole boundary exited. Operational wall, token and currency thresholds leave headroom below the reserved soft
/// accounting caps, with the worker as the stop's author; stdout silence raises attention at one stall limit and stops at two.
/// </summary>
public sealed class RunSupervisor
{
    /// <summary>The line a harness or its wrapper prints on its output to acknowledge a stop.</summary>
    public const string AcknowledgmentLine = """{"vericairn":"stop-acknowledged"}""";

    private const long OutputLimit = 16L * 1024 * 1024;
    private readonly string? confinementQualification;
    private readonly object gate = new();
    private readonly ContainedProcess process;
    private readonly IAgentLauncher launcher;
    private readonly RunDirectory directory;
    private readonly WorkerOptions options;
    private readonly RunObservedState state;
    private readonly TimeSpan wallTime;
    private readonly long launchedTick;
    private long transmittedTick;
    private readonly long wallMinutes;
    private readonly long? tokenCap;
    private readonly RunLimits? limits;
    private readonly Thread[] readers;
    private long written;
    private long? tokens;
    private bool tokensIncomplete;
    private bool usageInFlight;
    private long? price;
    private string? priceUnit;
    private DateTimeOffset? transmitted;
    private TimeSpan grace;
    private bool hurried;
    private readonly Func<RunLiveness, string?>? attention;
    private long lastEventTick;
    private readonly string workspace;
    private readonly IReadOnlyList<string> permitted;
    private readonly IReadOnlyDictionary<string, string> environment;
    private readonly HashSet<string> actions = new(StringComparer.Ordinal);
    private readonly Queue<string> actionOrder = new();
    private readonly RunWatch watch;
    private readonly Dictionary<string, long> usageSnapshots = new(StringComparer.Ordinal);
    private readonly Func<RunSignal, string?>? signalAttention;
    private long? failedStateWriteHeartbeat;
    private readonly HashSet<string> retrievalTools;
    private readonly Dictionary<string, string?> sourceResults = new(StringComparer.Ordinal);
    private long sourceInvocations;

    private RunSupervisor(ContainedProcess process, IAgentLauncher launcher, RunDirectory directory, WorkerOptions options, RunObservedState state, DateTimeOffset launchedAt, long wallMinutes, long? tokenCap, RunLimits? limits, TimeSpan stallLimit, Func<RunLiveness, string?>? attention, string workspace, IReadOnlyList<string> permitted, RunWatchSettings watchSettings, decimal? historyRate, Func<RunSignal, string?>? signalAttention, JsonElement? execution, IReadOnlyDictionary<string, string> environment)
    {
        this.process = process;
        this.launcher = launcher;
        this.directory = directory;
        confinementQualification = execution is JsonElement selection
            ? RunExposure.Text(RunExposure.Child(selection, "confinement"), "record") : null;
        this.options = options;
        this.state = state;
        this.wallMinutes = wallMinutes;
        this.tokenCap = tokenCap;
        this.limits = limits;
        this.attention = attention;
        this.workspace = workspace;
        this.permitted = permitted;
        this.environment = environment;
        watch = new RunWatch(watchSettings, tokenCap, historyRate, execution, ContainsProvision);
        retrievalTools = RunSources.Tools(execution);
        this.signalAttention = signalAttention;
        state.Liveness = new RunLiveness((int)stallLimit.TotalSeconds, RecordParser.FormatTimestamp(launchedAt));
        LaunchedAt = launchedAt;
        launchedTick = options.Clock.GetTimestamp();
        lastEventTick = launchedTick;
        wallTime = limits?.WallTime ?? (options.Minute * wallMinutes);
        grace = options.Grace;
        readers =
        [
            new Thread(() => Pump(process.StandardOutput, false)) { IsBackground = true, Name = "vericairn-run-output" },
            new Thread(() => Pump(process.StandardError, true)) { IsBackground = true, Name = "vericairn-run-errors" },
        ];
        // Publish startup before either reader can mutate state or publish a newer stop observation.
        // Staging an initial snapshot concurrently would let it replace that newer observation later.
        Save();
        options.BeforeReadersStart?.Invoke(directory);
        foreach (Thread reader in readers)
        {
            reader.Start();
        }
    }

    /// <summary>When the harness started.</summary>
    public DateTimeOffset LaunchedAt { get; }

    /// <summary>The harness's process id.</summary>
    public int ProcessId => process.Id;

    internal bool NativeResourcesClosed => process.IsClosed;
    internal Task WhenNativeResourcesClosed => process.WhenClosed;

    /// <summary>
    /// Starts a harness: the command line in the workspace with the environment given and nothing else, its standard input closed so
    /// that it never waits on one. Throws <see cref="ProviderRefusedException"/> when it cannot be started.
    /// </summary>
    public static RunSupervisor Start(string run, IReadOnlyList<string> command, string workspace, IReadOnlyDictionary<string, string> environment, IAgentLauncher launcher, RunDirectory directory, WorkerOptions options, long wallMinutes, long? tokenCap, RunLimits? limits = null, TimeSpan? stallLimit = null, Func<RunLiveness, string?>? attention = null, IReadOnlyList<string>? permitted = null, RunWatchSettings? watchSettings = null, decimal? historyRate = null, Func<RunSignal, string?>? signalAttention = null, JsonElement? execution = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(options);
        if (command.Count == 0)
        {
            throw new ProviderRefusedException("The launcher named no command.");
        }

        var info = new ProcessStartInfo(command[0])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workspace,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (string argument in command.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Clear();
        environment = new Dictionary<string, string>(environment, WorkerEnvironment.Names);
        foreach ((string name, string value) in environment)
        {
            info.Environment[name] = value;
        }

        ContainedProcess process;
        try
        {
            process = ContainedProcess.Start(info);
            process.WindowsJobInventory = options.WindowsJobInventory;
        }
        catch (Win32Exception exception)
        {
            throw new ProviderRefusedException($"{command[0]} could not be started here: {exception.Message}", exception);
        }

        DateTimeOffset launchedAt = options.Clock.GetUtcNow();
        var state = new RunObservedState
        {
            Run = run,
            Supervisor = Environment.ProcessId,
            SupervisorStartedUtcTicks = RunProcesses.StartedUtcTicks(Environment.ProcessId),
            HeartbeatSeconds = options.Heartbeat.TotalSeconds,
            MinuteTicks = options.Minute.Ticks,
            ProcessId = process.Id,
            ProcessStartedUtcTicks = RunProcesses.StartedUtcTicks(process.Id),
            LaunchedAt = RecordParser.FormatTimestamp(launchedAt),
            Heartbeat = RecordParser.FormatTimestamp(launchedAt),
        };
        try
        {
            var supervisor = new RunSupervisor(process, launcher, directory, options, state, launchedAt, wallMinutes, tokenCap, limits, stallLimit ?? launcher.StallLimit, attention, workspace, permitted ?? [], watchSettings ?? launcher.WatchDefaults, historyRate, signalAttention, execution, environment);
            return supervisor;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            process.Detach();
            throw new RunLaunchException(launchedAt, exception, process.WhenClosed);
        }
    }

    /// <summary>
    /// Observes the harness until its exit is observed, and returns what it ended with; null when the worker gives up observing it
    /// first, which leaves the run in flight, since a supervision that ends is not a stopped run.
    /// </summary>
    public RunOutcome? Supervise(CancellationToken abandon)
    {
        using var outputGuard = ClaudeOutputSecrets.Protect(options.SetupToken);
        try
        {
            return Observe(abandon);
        }
        finally
        {
            process.Detach(); // Idempotent; Close makes this a no-op after observed containment.
        }
    }

    private RunOutcome? Observe(CancellationToken abandon)
    {
        long? rootExitedTick = null;
        while (true)
        {
            bool rootExited = process.WaitForExit(options.Heartbeat);
            if (rootExited)
            {
                rootExitedTick ??= options.Clock.GetTimestamp();
                if (BoundaryExited())
                {
                    break;
                }

                Thread.Sleep(options.Heartbeat);
            }

            if (abandon.IsCancellationRequested)
            {
                process.Detach();
                return null;
            }

            DateTimeOffset now = options.Clock.GetUtcNow();
            lock (gate)
            {
                state.Heartbeat = RecordParser.FormatTimestamp(now);
                state.Heartbeats++;
                state.Tokens = tokensIncomplete || usageInFlight ? null : tokens;
                ObserveRate();
                PublishSignals();
                TimeSpan silence = options.Clock.GetElapsedTime(lastEventTick);
                RunLiveness liveness = state.Liveness!;
                if (silence.TotalSeconds >= liveness.StallSeconds)
                {
                    liveness = liveness with { AttentionAt = liveness.AttentionAt ?? RecordParser.FormatTimestamp(now) };
                    if (liveness.Attention is null)
                    {
                        try
                        {
                            liveness = liveness with { Attention = attention?.Invoke(liveness) };
                        }
                        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
                        {
                            // Attention recording is retried; a failed record must never prevent containment.
                        }
                    }

                    state.Liveness = liveness;
                }

                if (state.Stop is null)
                {
                    // The root's exit and the boundary's exit are separate observations. In particular, Windows' hidden
                    // console host can finish just after its client. Keep the reservation and retry inventory for one
                    // shutdown grace before requesting a stop; normal boundary teardown is not a failed harness run.
                    if (rootExitedTick is long rootExit && options.Clock.GetElapsedTime(rootExit) >= options.Grace)
                    {
                        Begin(new StopRequest(RecordParser.FormatTimestamp(now), "worker", "the harness exited but its containment boundary was not observed empty within the shutdown grace"));
                    }
                    else if (ReadStopOrContain(now) is StopRequest asked)
                    {
                        Begin(asked);
                    }
                    else if (silence.TotalSeconds >= 2L * liveness.StallSeconds)
                    {
                        state.Liveness = liveness with { StoppedAt = RecordParser.FormatTimestamp(now) };
                        Begin(new StopRequest(RecordParser.FormatTimestamp(now), "worker", $"the worker observed the event stream silent for twice the stall limit of {liveness.StallSeconds.ToString(CultureInfo.InvariantCulture)} seconds"));
                    }
                    else if (options.Clock.GetElapsedTime(launchedTick) >= wallTime)
                    {
                        Begin(new StopRequest(RecordParser.FormatTimestamp(now), "worker", $"the run reached its wall-time stop threshold below its allowance of {wallMinutes.ToString(CultureInfo.InvariantCulture)} wall minutes, reserving shutdown headroom"));
                    }
                    else if ((limits?.Tokens ?? tokenCap) is long cap && tokens >= cap)
                    {
                        Begin(new StopRequest(RecordParser.FormatTimestamp(now), "worker", $"the tokens the harness reported reached the operational threshold of {cap.ToString(CultureInfo.InvariantCulture)}, below the reserved cap of {tokenCap?.ToString(CultureInfo.InvariantCulture)}"));
                    }
                    else if (limits?.Currency is long currency && priceUnit == limits.CurrencyUnit && price >= currency)
                    {
                        Begin(new StopRequest(RecordParser.FormatTimestamp(now), "worker", "the reported currency reached its operational threshold below the reserved cap"));
                    }
                }
                else
                {
                    ApplyContainment(now);
                    if (transmitted is not null && options.Clock.GetElapsedTime(transmittedTick) >= grace)
                    {
                        Escalate(now);
                    }
                }

                Save();
            }
        }

        foreach (Thread reader in readers)
        {
            reader.Join(TimeSpan.FromSeconds(5));
        }

        // Freeze forwarding before the last snapshot, including requests still finishing when the harness exited.
        options.StopAdapter?.Invoke();
        lock (gate)
        {
            // The boundary has exited. Artifact discrepancies remain observations, not a new stop of an exited process.
            foreach (HarnessExecution report in launcher.ReadExecutionArtifacts(directory.Path))
            {
                _ = watch.Reported(report);
            }
            state.Execution = ExecutionObserved();
            for (int retry = 0; retry < 3; retry++)
            {
                PublishSignals();
            }
            DateTimeOffset exited = options.Clock.GetUtcNow();
            state.ExitCode = process.ExitCode;
            state.ExitedAt = RecordParser.FormatTimestamp(exited);
            state.Tokens = tokensIncomplete || usageInFlight ? null : tokens;
            if (state.Stop is not null)
            {
                state.Stop = state.Stop with { ContainedAt = RecordParser.FormatTimestamp(exited) };
            }

            var outcome = new RunOutcome(process.ExitCode, LaunchedAt, exited, state.Heartbeats, tokensIncomplete || usageInFlight ? null : tokens, price, priceUnit, state.Stop, state.EscalationFailure, state.Liveness, options.Clock.GetElapsedTime(launchedTick), state.Signals.ToArray(), state.Execution);
            state.Outcome = outcome;
            Save();
            process.Close();
            return outcome;
        }
    }

    // Retain settlement-only audits as well as the exit, before any estate write can fail.
    internal void RetainSettlement(RunOutcome outcome, RunScope scope, WorkspaceCommits? commits = null, bool prepared = false)
    {
        lock (gate)
        {
            state.Outcome = outcome;
            state.Scope = scope;
            state.Commits = commits;
            state.SettlementPrepared = prepared;
            state.Signals = [.. outcome.Signals ?? []];
            Save();
        }
    }

    /// <summary>Records in the run's state on this machine that its settlement was recorded, or why it was not.</summary>
    public void Settled(string? status, string? problem) => Settled(status, problem, null);

    internal void Settled(string? status, string? problem, Problem? settlementProblem)
    {
        lock (gate)
        {
            state.Settled = status;
            state.Problem = problem;
            state.SettlementProblem = settlementProblem is { Findings.Count: > 0 } ? settlementProblem : null;
            Save();
        }
    }

    private bool BoundaryExited()
    {
        try
        {
            return process.BoundaryExited();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// From 0.9.4 (OPS-21): the stop drill's escalation once its limit passed. The stop asked of the run, or the next one, escalates at the
    /// next heartbeat instead of after its grace; containment still requires observing the whole boundary exited.
    /// </summary>
    internal void EscalateNow()
    {
        lock (gate)
        {
            hurried = true;
            grace = TimeSpan.Zero;
        }
    }

    private void Begin(StopRequest request)
    {
        grace = hurried ? TimeSpan.Zero : request.GraceSeconds is int seconds and >= 0 ? TimeSpan.FromSeconds(seconds) : options.Grace;
        state.Stop = new RunStop(request.RequestedAt, request.RequestedBy, request.Reason);
        var transmission = new StringBuilder();
        options.BeforeTransmission?.Invoke();
        try
        {
            directory.TransmitStop(request);
            transmission.Append("the stop file the harness is told of in VERICAIRN_STOP_FILE");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The reason can name a path on this machine, which never enters a record.
            transmission.Append("no stop file, which could not be written here");
        }

        if (OperatingSystem.IsWindows())
        {
            transmission.Append("; Windows has no signal a windowless process receives, so a harness that does not watch the file is contained by escalation");
        }
        else
        {
            string? failure = Signal(force: false);
            transmission.Append(failure is null ? ", and SIGTERM to the whole process group" : $"; SIGTERM was not sent ({failure})");
        }

        transmittedTick = options.Clock.GetTimestamp();
        transmitted = options.Clock.GetUtcNow();
        state.Stop = state.Stop with { TransmittedAt = RecordParser.FormatTimestamp(transmitted.Value), Transmission = transmission.ToString() };
    }

    private void ApplyContainment(DateTimeOffset now)
    {
        if (grace == TimeSpan.Zero || state.Stop is not { Reason: string previous, EscalatedAt: null }) return;
        StopRequest? containment;
        try { containment = directory.ReadContainment(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // The original stop remains in force. A failed read cannot postpone its escalation.
            return;
        }
        if (containment is not { GraceSeconds: 0 } || containment.SupersedesReason != previous) return;

        grace = TimeSpan.Zero;
        state.Stop = new RunStop(containment.RequestedAt, containment.RequestedBy, containment.Reason,
            TransmittedAt: RecordParser.FormatTimestamp(now),
            Transmission: "the worker applied the zero-grace containment request to the earlier stop");
    }

    private StopRequest? ReadStopOrContain(DateTimeOffset now)
    {
        try
        {
            return directory.ReadStop();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only an absent request means no stop was asked. An inaccessible or malformed request
            // must not detach the supervisor or suppress containment. Keep the reason in the outcome;
            // never overwrite the original request or retain an exception's machine-specific text.
            return new StopRequest(RecordParser.FormatTimestamp(now), "worker", "the worker could not read the stop request; containing the run because the requested stop cannot be safely ruled out");
        }
    }

    private void Escalate(DateTimeOffset now)
    {
        string? failure = Signal(force: true);
        if (failure is not null)
        {
            state.EscalationFailure = "Containment escalation failed; it will be retried: " + failure;
            return;
        }

        if (state.Stop!.EscalatedAt is not null)
        {
            return;
        }

        state.Stop = state.Stop with { EscalatedAt = RecordParser.FormatTimestamp(now), Escalation = $"the harness had not stopped {grace.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds after the stop was transmitted, so termination of its containment boundary was requested; containment requires observing the whole boundary empty" };
    }

    private void Acknowledge(string how)
    {
        lock (gate)
        {
            if (state.Stop is { TransmittedAt: not null, AcknowledgedAt: null })
            {
                state.Stop = state.Stop with { AcknowledgedAt = RecordParser.FormatTimestamp(options.Clock.GetUtcNow()), Acknowledgment = how };
                Save();
            }
        }
    }

    private void Pump(StreamReader reader, bool errors)
    {
        using var outputGuard = ClaudeOutputSecrets.Protect(options.SetupToken);
        var redactor = launcher.Launcher == "claude-code" ? new SecretShapes.OutputRedactor(containsProvision: ContainsProvision) : null;
        try
        {
            while (reader.ReadLine() is string line)
            {
                if (redactor is null)
                {
                    LogLine(RedactHarnessText(line));
                }
                else
                {
                    foreach ((string safe, _) in redactor.Push(line)) LogLine(safe);
                }
                if (errors)
                {
                    continue;
                }

                lock (gate)
                {
                    lastEventTick = options.Clock.GetTimestamp();
                    state.Liveness = state.Liveness! with { LastEventAt = RecordParser.FormatTimestamp(options.Clock.GetUtcNow()) };
                    options.AfterEvent?.Invoke();
                }

                if (IsAcknowledgment(line))
                {
                    Acknowledge("the harness printed its acknowledgment on its output");
                    continue;
                }

                HarnessSignal? signal = null;
                try
                {
                    // Inspect the original structure and command semantics. Only sanitized text leaves observation.
                    signal = launcher.Read(line);
                    bool? redacted = null;
                    foreach (HarnessAction action in launcher.ReadActions(line))
                    {
                        bool redactFingerprint = redacted ??= RedactHarnessText(line) != line;
                        lock (gate)
                        {
                            if (CommandAudit.TryFingerprint(action) is string fingerprint)
                            {
                                string identity = action.Id + ":" + fingerprint;
                                if (!actions.Add(identity))
                                {
                                    continue;
                                }

                                actionOrder.Enqueue(identity);
                                if (actionOrder.Count > 4096)
                                {
                                    actions.Remove(actionOrder.Dequeue());
                                }
                            }

                            // A retrieval run's admitted web tools reach public hosts by its brief's permission (RUN-04); what they were
                            // asked for is judged below instead, and every other code of the audit still applies.
                            bool retrieving = retrievalTools.Contains(action.Tool);
                            foreach (RunSignal observation in CommandAudit.Inspect(action, workspace, permitted, environment, options.BeforeCredentialCheck))
                            {
                                if (retrieving && observation.Code == "network" && observation.Severity == "warning") continue;
                                AddSignal(redactFingerprint ? observation with { Fingerprint = null } : observation);
                            }

                            foreach (RunSignal observation in watch.Action(action))
                            {
                                AddSignal(redactFingerprint ? observation with { Fingerprint = null } : observation);
                            }

                            if (retrieving)
                            {
                                DateTimeOffset now = options.Clock.GetUtcNow();
                                if (RunSources.Address(action) is string address && !RetrievalAdmission.PublicAddress(address))
                                {
                                    AddSignal(new RunSignal("network", "critical", RecordParser.FormatTimestamp(now), "A web tool was asked for an address that is not public (this machine, a private, link-local or local-only host, user information, or a scheme other than http or https); the address stays in the run's custody."));
                                }

                                string source = (++sourceInvocations).ToString(CultureInfo.InvariantCulture);
                                // The harness can reuse its id; log each invocation, but do not attribute an ambiguous result.
                                bool unique = sourceResults.TryAdd(action.Id, source);
                                if (!unique) sourceResults[action.Id] = null;
                                if (!RunSources.Invoked(directory, action, source, now, RedactHarnessText) || !unique) SourcesIncomplete();
                            }
                        }
                    }

                    foreach (HarnessToolResult result in launcher.ReadToolResults(line))
                    {
                        lock (gate)
                        {
                            if (sourceResults.GetValueOrDefault(result.Id) is string source)
                            {
                                sourceResults[result.Id] = null;
                                var retained = result with { Id = source, Content = RedactHarnessText(result.Content) };
                                if (!RunSources.Retrieved(directory, retained, options.Clock.GetUtcNow())) SourcesIncomplete();
                            }
                        }
                    }
                    if (launcher.ReadExecution(line) is HarnessExecution reported)
                    {
                        lock (gate)
                        {
                            foreach (RunSignal observation in watch.Reported(reported)) AddSignal(observation);
                            state.Execution = ExecutionObserved();
                        }
                    }
                }
                catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or CanonicalJsonException
                    or ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or TimeoutException)
                {
                    lock (gate)
                    {
                        tokensIncomplete = true;
                        AddSignal(new RunSignal("audit-unverified", "warning", RecordParser.FormatTimestamp(options.Clock.GetUtcNow()), "The worker could not fully inspect a harness event; usage and command audit may be incomplete."));
                    }
                }

                lock (gate)
                {
                    state.Output = RecordParser.FormatTimestamp(options.Clock.GetUtcNow());
                    tokensIncomplete |= signal?.UsageIncomplete == true;
                    if (signal?.UsageStarted == true)
                    {
                        usageInFlight = true;
                    }

                    if (signal?.UsageCompleted == true)
                    {
                        usageInFlight = false;
                    }

                    try
                    {
                        if (signal is { UsageId: string usageId, UsageTokens: long snapshot })
                        {
                            long previous = usageSnapshots.GetValueOrDefault(usageId);
                            if (snapshot < previous || snapshot < 0 || usageSnapshots.Count >= 4096 && !usageSnapshots.ContainsKey(usageId))
                            {
                                tokensIncomplete = true;
                            }
                            else
                            {
                                tokens = checked((tokens ?? 0) + snapshot - previous);
                                usageSnapshots[usageId] = snapshot;
                            }
                        }

                        if (signal?.Tokens is long total)
                        {
                            if (total < 0 || total < tokens)
                            {
                                tokensIncomplete = true;
                            }
                            else
                            {
                                tokens = total;
                            }
                        }

                        if (signal?.TokensAdded is long added)
                        {
                            if (added < 0)
                            {
                                tokensIncomplete = true;
                            }
                            else
                            {
                                tokens = checked((tokens ?? 0) + added);
                            }
                        }
                    }
                    catch (OverflowException)
                    {
                        tokensIncomplete = true;
                    }

                    if (signal?.Price is long cost)
                    {
                        price = cost;
                        priceUnit = signal.PriceUnit;
                    }

                    ObserveRate();
                }

                if (signal?.Acknowledged == true)
                {
                    Acknowledge("the harness reported it, as its launcher reads its output");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Output closure proves no exit; the whole launch boundary must be observed exited.
        }
        finally
        {
            if (redactor is not null)
                foreach ((string safe, _) in redactor.Complete()) LogLine(safe);
        }

        void LogLine(string safe) => Log(errors ? "[stderr] " + safe : safe);
    }

    private bool ContainsProvision(string text) => options.SetupToken?.ContainsFragment(text) == true
        || ClaudeOutputSecrets.ContainsActiveFragment(text, except: options.SetupToken);

    private string RedactHarnessText(string text) => launcher.Launcher == "claude-code"
        ? SecretShapes.RedactOutput(text, containsProvision: ContainsProvision)
        : ContainsProvision(text) ? "<secret>" : text;

    // A source the worker could not retain or log leaves the run's sources incomplete, which settlement records.
    private void SourcesIncomplete()
    {
        RunSources.MarkIncomplete(directory);
        AddSignal(new RunSignal("audit-unverified", "warning", RecordParser.FormatTimestamp(options.Clock.GetUtcNow()), "The worker could not log, retain or attribute a retrieved source in the run's custody; the run's recorded sources are incomplete."));
    }

    private void Log(string line)
    {
        lock (gate)
        {
            if (written > OutputLimit)
            {
                return;
            }

            try
            {
                File.AppendAllText(directory.OutputLog, line + "\n");
                written += line.Length + 1;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The log is a convenience on this machine; the run goes on without it.
            }
        }
    }

    private void AddSignal(RunSignal signal)
    {
        if (confinementQualification is not null && HarnessConfinement.IsCriticalObservation(signal.Code))
        {
            HarnessConfinement.MarkUnverified(directory.Estate, confinementQualification);
            signal = signal with { Severity = "critical" };
        }

        if (state.Signals.All(s => s.Code != signal.Code || s.Severity != signal.Severity))
        {
            state.Signals.Add(signal);
            if (signal.Severity == "critical" && state.Stop is null)
            {
                // The worker requests this stop on its own clock, which also stamps its transmission and containment, so the
                // recorded order holds whichever clock stamped the signal.
                Begin(new StopRequest(RecordParser.FormatTimestamp(options.Clock.GetUtcNow()), "worker", $"Critical {signal.Code} signal: {signal.Summary}"));
            }

            Save();
        }
    }

    private void PublishSignals()
    {
        for (int i = 0; i < state.Signals.Count; i++)
        {
            RunSignal signal = state.Signals[i];
            if (signal.Attention is not null)
            {
                continue;
            }

            try
            {
                if (signalAttention?.Invoke(signal) is string recorded)
                {
                    state.Signals[i] = signal with { Attention = recorded };
                    Save();
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Retry on the next observation. Recording an attention item never gates a critical stop.
            }
        }
    }

    private void ObserveRate()
    {
        foreach (RunSignal observation in watch.Usage(tokensIncomplete ? null : tokens, options.Clock.GetElapsedTime(launchedTick)))
        {
            AddSignal(observation);
        }
    }

    private void Save()
    {
        try
        {
            if (options.AdapterMeasurement is not null) state.Execution = ExecutionObserved();
            directory.Write(state);
            failedStateWriteHeartbeat = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // State remains authoritative in memory. Retrying publication must never end observation,
            // including during startup, acknowledgment, containment and settlement. A failure that
            // survives a heartbeat also needs attention, independently of whether this file recovers.
            long firstFailure = failedStateWriteHeartbeat ??= state.Heartbeats;
            if (state.Heartbeats <= firstFailure) return;

            const string summary = "The worker could not persist its run observation across heartbeats; supervision continues in memory and publication will be retried.";
            int existing = state.Signals.FindIndex(s => s.Code == "audit-unverified" && s.Severity == "warning");
            if (existing < 0)
            {
                // Do not call AddSignal here: it calls Save. The next observation publishes attention.
                state.Signals.Add(new RunSignal("audit-unverified", "warning", RecordParser.FormatTimestamp(options.Clock.GetUtcNow()), summary));
            }
            else if (!state.Signals[existing].Summary.Contains(summary, StringComparison.Ordinal))
            {
                RunSignal signal = state.Signals[existing];
                int available = 2000 - summary.Length - 1; // The existing record contract bounds a signal summary.
                state.Signals[existing] = signal with { Summary = signal.Summary[..Math.Min(signal.Summary.Length, available)] + " " + summary };
            }
        }
    }

    private JsonElement? ExecutionObserved()
    {
        JsonElement? observed = watch.ExecutionObserved;
        if (options.AdapterMeasurement is null) return observed;
        JsonObject facts = observed is JsonElement value ? JsonNode.Parse(value.GetRawText())!.AsObject() : new JsonObject();
        facts["adapter"] = options.AdapterMeasurement();
        return JsonSerializer.SerializeToElement(facts);
    }

    private static bool IsAcknowledgment(string line)
    {
        string trimmed = line.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.Contains("\"vericairn\"", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(trimmed);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("vericairn", out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() == "stop-acknowledged";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private string? Signal(bool force)
    {
        try
        {
            options.BeforeSignal?.Invoke(force);
            process.Signal(force);
            return null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return "the boundary could not be signalled";
        }
    }
}
